using System.Text.Json;
using System.Text.Json.Serialization;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;
using Npgsql;

namespace Slogs.Data;

public sealed record SessionCorrection(Guid EntryId, DateTime Version, string CategoryPath,
    string Title, LlmWikiActivationProfile? Activation, string? CurrentContent, bool FullReadRequired,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool RepeatedDecision = false);
public sealed record SessionCorrectionReview(Guid EntryId, DateTime Version, string Disposition, string Evidence);
internal sealed record SessionCorrectionVersion(Guid EntryId, DateTime Version);

public sealed partial class LlmWikiService
{
    private const string PrivateRule = """e."OwnerUserName"=@owner AND NOT e."IsPublic" """;
    private const string VerifiedTurn = """c."Owner"=@owner AND c."Verified" AND c."EntryId" IS NOT NULL """;

    internal async Task<List<(Guid Id, string Title)>> CorrectionTargetsAsync(string user, string category, Guid? target)
    {
        var owner = NormalizeUser(user);
        await using var db = await dbFactory.CreateDbContextAsync();
        var query = db.LlmWikiEntries.AsNoTracking().Where(e => e.OwnerUserName == owner && !e.IsPublic && e.CategoryPath == category);
        if (target.HasValue) query = query.Where(e => e.Id == target.Value);
        var entries = await query.OrderByDescending(e => e.UpdatedAt).ThenBy(e => e.Id).Take(12)
            .Select(e => new { e.Id, e.Title }).ToListAsync();
        return entries.Select(e => (e.Id, e.Title)).ToList();
    }

    internal async Task<(List<SessionCorrection> Rules, string Revision, bool Unchanged)> SessionCorrectionsAsync(
        string user, Guid after, int limit, string? categoryPath, bool indexOnly, string? knownRevision)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        // An identical merge preserves UpdatedAt. A new verified intake still changes
        // priority and revision. Replaying the same intake does neither. Keep the
        // index, ID cursor and revision within a single owner-scoped snapshot.
        cmd.CommandText = $"""
            WITH confirmed AS (
                SELECT c."EntryId", c."Turn", c."DecisionHash", max(c."RegisteredAt") AS "RegisteredAt"
                FROM "LlmWikiCorrectionTurns" c WHERE {VerifiedTurn}
                GROUP BY c."EntryId", c."Turn", c."DecisionHash"
            ), latest AS (
                SELECT DISTINCT ON (c."EntryId") c."EntryId", c."Turn", c."RegisteredAt",
                    c."DecisionHash" <> '' AND count(*) OVER (PARTITION BY c."EntryId",c."DecisionHash") > 1 AS repeated
                FROM confirmed c
                ORDER BY c."EntryId", c."RegisteredAt" DESC, c."Turn", c."DecisionHash"
            ), eligible AS (
                SELECT e."Id", e."UpdatedAt", c."Turn", c.repeated, greatest(e."UpdatedAt", c."RegisteredAt") AS priority
                FROM "LlmWikiEntries" e JOIN latest c ON c."EntryId"=e."Id"
                WHERE {PrivateRule}
                  AND (@category IS NULL OR e."CategoryPath" = @category OR starts_with(e."CategoryPath", @category || '/'))
            ), snapshot AS (
                SELECT encode(sha256(convert_to(jsonb_build_array(@owner, @category,
                    jsonb_agg(jsonb_build_array("Id",extract(epoch from "UpdatedAt"),"Turn",repeated)
                        ORDER BY priority DESC, "Id"))::text,
                    'UTF8')), 'hex') AS revision FROM eligible
            )
            SELECT s.revision, a."Id" IS NOT NULL, p."Id",p."UpdatedAt",p."CategoryPath",p."Title",p."SourcePrompt",p.body,p.repeated
            FROM snapshot s LEFT JOIN eligible a ON a."Id"=@after
            LEFT JOIN LATERAL (
                SELECT e."Id",e."UpdatedAt",e."CategoryPath",e."Title",e."SourcePrompt",r.priority,r.repeated,
                       CASE WHEN NOT @indexOnly AND length(e."Content") <= 2000 THEN e."Content" END AS body
                FROM eligible r JOIN "LlmWikiEntries" e ON e."Id"=r."Id"
                WHERE (@first AND s.revision IS DISTINCT FROM @known
                       OR r.priority < a.priority
                       OR r.priority = a.priority AND r."Id" > a."Id")
                ORDER BY r.priority DESC, r."Id" LIMIT @limit
            ) p ON true
            ORDER BY p.priority DESC, p."Id"
            """;
        cmd.Parameters.Add(new NpgsqlParameter("owner", NormalizeUser(user)));
        cmd.Parameters.Add(new NpgsqlParameter("after", after));
        cmd.Parameters.Add(new NpgsqlParameter("first", after == Guid.Empty));
        cmd.Parameters.Add(new NpgsqlParameter("known", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)knownRevision ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("indexOnly", indexOnly));
        cmd.Parameters.Add(new NpgsqlParameter("limit", limit));
        cmd.Parameters.Add(new NpgsqlParameter("category", NpgsqlTypes.NpgsqlDbType.Text)
        {
            Value = (object?)categoryPath ?? DBNull.Value
        });
        await using var reader = await cmd.ExecuteReaderAsync();
        var rules = new List<SessionCorrection>();
        if (!await reader.ReadAsync()) throw new InvalidOperationException("SESSION_SNAPSHOT_MISSING");
        var revision = reader.GetString(0);
        if (after != Guid.Empty && (!reader.GetBoolean(1) || knownRevision is not null && revision != knownRevision))
            throw new ArgumentException("SESSION_INDEX_CHANGED: Refresh the first page without after. Review changed rules before continuing.");
        do
        {
            if (reader.IsDBNull(2)) break;
            rules.Add(new(reader.GetGuid(2), reader.GetDateTime(3), reader.GetString(4), reader.GetString(5),
                LlmWikiActivationProfile.Read(reader.GetString(6)), reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(7), reader.GetBoolean(8)));
        } while (await reader.ReadAsync());
        return (rules, revision, after == Guid.Empty && revision == knownRevision);
    }

    internal async Task<List<SessionCorrectionVersion>> SessionCorrectionVersionsAsync(string user)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Database.SqlQueryRaw<SessionCorrectionVersion>($"""
            SELECT e."Id" AS "EntryId", e."UpdatedAt" AS "Version"
            FROM "LlmWikiEntries" e WHERE {PrivateRule}
              AND EXISTS (SELECT 1 FROM "LlmWikiCorrectionTurns" c WHERE {VerifiedTurn} AND c."EntryId"=e."Id")
            ORDER BY e."Id"
            """, new NpgsqlParameter("owner", NormalizeUser(user))).ToListAsync();
    }
}

public sealed partial class LlmWikiMcpTools
{
    private static readonly JsonSerializerOptions SessionJson = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    };
    private const int SessionPageSize = 12;
    private const int IndexPageSize = 48;
    private const string ReviewHelp = "JSON array of current private rules with entryId, version, disposition (applied or outside-scope), and concrete evidence (action taken or scope reason). Keep this owner context private.";
    private const string ReviewWorkflow = "Finish pendingCorrections under the original IDs and list remaining durable corrections after each batch. Apply matching rules, read long entries and follow nextAfter until null. Before finishing, use llm_wiki_validate_session_corrections or the same check in final progress preparation or repair when sessionReview.passed is true. Recheck if rules or pending corrections change.";
    private sealed record SessionReviewOutcome(bool Passed, IReadOnlyList<string> Failures)
    {
        public bool ExternalActionVerified => false;
    }

    [McpServerTool(Name = "llm_wiki_session_corrections", ReadOnly = true)]
    [Description("Read private corrections before producing the first matching output. Pass categoryPath for a focused list including descendants. Keep the same category across pages. Pending corrections are available on the first page for recovery by their original intake IDs.")]
    public async Task<string> SessionCorrectionsAsync(Guid? after = null,
        [Description("Optional category path; matches that category and descendants.")] string? categoryPath = null,
        [Description("Use true to scan up to 48 rule profiles per page without bodies. Keep following nextAfter. Read matching and unprofiled entries before applying. Pending decisions remain available on the first page.")] bool indexOnly = false,
        [Description("Pass revision with after to detect a changed list. Without after, supply it only if the complete same-scope index is still available. unchanged=true reuses that index; always process pendingCorrections and reassess applicability.")] string? knownRevision = null)
    {
        var user = RequireUser();
        var watch = Stopwatch.StartNew();
        var category = categoryPath is null ? null : LlmWikiService.NormalizeCategoryFilter(categoryPath);
        if (category is { Length: 0 })
            throw new ArgumentException("SESSION_CORRECTION_CATEGORY_REQUIRED", nameof(categoryPath));
        if (knownRevision is not null && (knownRevision.Length != 64 || !knownRevision.All(char.IsAsciiHexDigit)))
            throw new ArgumentException("SESSION_REVISION_INVALID", nameof(knownRevision));
        var (response, count, unchanged) = await SessionPageAsync(user.UserName, after ?? Guid.Empty, category, indexOnly, knownRevision);
        return await RecordAuditAndReturnAsync(user, "llm_wiki_session_corrections",
            unchanged ? "private correction refresh" :
                indexOnly ? "private correction index" : "private correction rules",
            watch.Elapsed, response, resultCount: count);
    }

    private async Task<(string Response, int Count, bool Unchanged)> SessionPageAsync(string owner, Guid after, string? categoryPath = null,
        bool indexOnly = false, string? knownRevision = null)
    {
        // Both views use the same owner filter and ID cursor. A missing body always
        // requires an explicit read, even for a short rule in the index.
        var size = indexOnly ? IndexPageSize : SessionPageSize;
        var (page, revision, unchanged) = await llmWikiService.SessionCorrectionsAsync(owner, after, size + 1, categoryPath, indexOnly, knownRevision);
        var pending = after == Guid.Empty ? await llmWikiService.PendingCorrectionsAsync(owner, SessionPageSize, durableOnly: true) : [];
        var response = JsonSerializer.Serialize(new { scope = "owner-private", categoryPath, revision, unchanged,
            firstAction = unchanged
                ? "Reuse the complete index for this revision, reassess it for this task and check pendingCorrections. If the index was lost, request it without knownRevision."
                : "Latest changes or verified intakes first. Check scope before drafting. For a matching repeatedDecision, check how the rule is applied at the point of use. Repetition alone does not prove failure. Read matching fullReadRequired and unprofiled entries with llm_wiki_read (additionalEntryIds for a batch).",
            rules = page.Take(size), pendingCorrections = pending,
            nextAfter = page.Count > size ? page[size - 1].EntryId : (Guid?)null, guidance = ReviewWorkflow + " " + ReviewHelp
                + " Continue with after=nextAfter, knownRevision=revision, indexOnly=true. Reuse a complete index only while unchanged." }, SessionJson);
        return (response, Math.Min(page.Count, size), unchanged);
    }

    [McpServerTool(Name = "llm_wiki_validate_session_corrections", ReadOnly = true)]
    [Description("Before completing work verify coverage of every current private behavioral rule. The server independently enumerates this owner's rules. Final progress preparation and repair can return the same check.")]
    public async Task<string> ValidateSessionCorrectionsAsync([Description(ReviewHelp)] string sessionReviewJson)
    {
        var user = RequireUser();
        var watch = Stopwatch.StartNew();
        var failures = await SessionReviewErrorsAsync(user.UserName, sessionReviewJson);
        var result = new SessionReviewOutcome(failures.Count == 0, failures);
        return await RecordPolicyValidationAsync(user, "llm_wiki_validate_session_corrections", "private correction rules validation",
            watch.Elapsed, JsonSerializer.Serialize(result, SessionJson), result.Passed);
    }

    private async Task<List<string>> SessionReviewErrorsAsync(string owner, string? reviewJson, bool completing = true)
    {
        SessionCorrectionReview[]? reviews;
        try
        {
            reviews = string.IsNullOrWhiteSpace(reviewJson) ? [] :
                JsonSerializer.Deserialize<SessionCorrectionReview[]>(reviewJson, SessionJson);
        }
        catch (JsonException)
        {
            return ["SESSION_REVIEW_INVALID"];
        }
        if (reviews is null) return ["SESSION_REVIEW_INVALID"];
        var supplied = new Dictionary<Guid, SessionCorrectionReview>();
        foreach (var review in reviews)
            if (review is null || !supplied.TryAdd(review.EntryId, review)) return ["SESSION_REVIEW_DUPLICATE_OR_INVALID"];
        var failures = new List<string>();
        if (completing)
        {
            var pending = await llmWikiService.PendingCorrectionsAsync(owner, SessionPageSize, durableOnly: true);
            foreach (var correction in pending.Where(c => c.DecisionText is not null))
                failures.Add($"SESSION_CORRECTION_UNFINISHED:{correction.TurnId}:{correction.CandidateId}");
        }
        var rules = await llmWikiService.SessionCorrectionVersionsAsync(owner);
        foreach (var rule in rules)
        {
            if (!supplied.Remove(rule.EntryId, out var review)) failures.Add($"SESSION_RULE_MISSING:{rule.EntryId}");
            else if (review.Version.Kind == DateTimeKind.Unspecified || review.Version.ToUniversalTime() != rule.Version ||
                     review.Disposition is not ("applied" or "outside-scope") || string.IsNullOrWhiteSpace(review.Evidence))
                failures.Add($"SESSION_RULE_STALE_OR_UNACCOUNTED:{rule.EntryId}");
        }
        if (supplied.Count != 0) failures.Add("SESSION_RULE_UNKNOWN_FOR_OWNER");
        return failures;
    }
}
