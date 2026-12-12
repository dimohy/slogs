using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Slogs.Data;

internal sealed record LlmWikiMemoryActivity(
    DateTime CreatedAt, string Operation, string Outcome, Guid? TurnId, Guid? EntryId);

internal sealed record WikiToolUsage(string Tool, string Mode, int Calls, int Unsuccessful,
    int EmptySearches, long ResponseChars, long ElapsedMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ReadEntries,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? RereadEntriesWithin5Minutes)
{
    // Audit counts are observations, not evidence of a missing rule or a bad answer.
    // Point to a check the caller can perform without changing a verdict or permission.
    public string? NextCheck => Tool switch
    {
        "llm_wiki_prepare_progress_report" when Mode == "policy progress preparation" =>
            "화면에 표시할 때는 displayOnly=true로 같은 보고문을 받고, 보관할 때는 전체 보고서를 받으세요.",
        "llm_wiki_session_corrections" when Mode == "private correction rules" =>
            "indexOnly=true로 적용 범위를 끝까지 확인하세요. 이미 읽은 전체 목록이 남아 있으면 knownRevision으로 변경 여부를 확인하세요.",
        "llm_wiki_read" when Mode == "current entries without provenance" && Unsuccessful > 0 =>
            "complete와 missingEntryIds를 확인하세요. 이미 읽은 항목은 그대로 두고 누락된 항목의 범위와 ID를 확인하세요.",
        "llm_wiki_read" when Mode == "current entry without provenance" && Calls > 1 =>
            "같은 작업에 필요한 원문은 additionalEntryIds로 최대 8개까지 함께 읽으세요. 5분 안에 다시 읽은 횟수에는 변경 확인도 포함됩니다.",
        _ when EmptySearches > 0 => "결과가 없었던 검색의 범위와 용어를 확인하고, 이미 아는 항목은 직접 읽으세요.",
        _ when Unsuccessful > 0 => "실패한 응답과 입력을 대조하고, 실패 원인을 고친 뒤 같은 검사를 다시 실행하세요.",
        _ => null
    };
}

public sealed partial class LlmWikiService
{
    internal const string MemoryActivitySchema = """
        ALTER TABLE "LlmWikiMcpAudits"
            ADD COLUMN IF NOT EXISTS "MemoryTurnId" uuid,
            ADD COLUMN IF NOT EXISTS "MemoryEntryId" uuid,
            ADD COLUMN IF NOT EXISTS "MemoryOutcome" varchar(80);
        CREATE INDEX IF NOT EXISTS "IX_LlmWikiMcpAudits_MemoryActivity"
            ON "LlmWikiMcpAudits" ("OwnerUserName", "CreatedAt" DESC, "Id" DESC)
            WHERE "MemoryOutcome" IS NOT NULL;
        """;

    private static Task RecordMemoryActivityAsync(SlogsDbContext db, string owner,
        string operation, string outcome, Guid? turnId = null, Guid? entryId = null,
        bool succeeded = true, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO "LlmWikiMcpAudits"
                ("Id","OwnerUserName","ToolName","ResponseMode","Succeeded","CreatedAt","MemoryTurnId","MemoryEntryId","MemoryOutcome")
            VALUES ({Guid.NewGuid()},{owner},{"llm_wiki_" + operation},'memory activity',{succeeded},clock_timestamp(),{turnId},{entryId},{outcome})
            """, cancellationToken);

    internal async Task RecordMemoryActivityAsync(string owner, string operation, string outcome,
        Guid? turnId = null, Guid? entryId = null, bool succeeded = true)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await RecordMemoryActivityAsync(db, NormalizeUser(owner), operation, outcome, turnId, entryId, succeeded);
    }

    internal async Task<List<LlmWikiMemoryActivity>> GetMemoryActivityAsync(
        string owner, int limit, Guid? turnId, DateTime sinceUtc)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Database.SqlQuery<LlmWikiMemoryActivity>($"""
            SELECT "CreatedAt", "ToolName" AS "Operation", "MemoryOutcome" AS "Outcome",
                   "MemoryTurnId" AS "TurnId", "MemoryEntryId" AS "EntryId"
            FROM "LlmWikiMcpAudits"
            WHERE "OwnerUserName"={NormalizeUser(owner)} AND "MemoryOutcome" IS NOT NULL
                AND "CreatedAt">={sinceUtc} AND ({turnId}::uuid IS NULL OR "MemoryTurnId"={turnId})
            ORDER BY "CreatedAt" DESC, "Id" DESC LIMIT {limit}
            """).ToListAsync();
    }

    internal async Task<List<WikiToolUsage>> GetToolUsageAsync(string owner, DateTime since, DateTime until)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        // The event list is paged and can contain several rows per correction.
        // Count returned IDs across both batch and single reads. Keep them local to
        // the query. A reread can be necessary, for example after a new version.
        return await db.Database.SqlQuery<WikiToolUsage>($"""
            WITH audits AS (
                SELECT "Id","CreatedAt","ToolName","ResponseMode","Succeeded","ResultCount","ResponseChars","ElapsedMs",
                    CASE WHEN "ToolName"='llm_wiki_read' THEN "ResultIdsJson" END AS ids
                FROM "LlmWikiMcpAudits"
                WHERE "OwnerUserName"={NormalizeUser(owner)} AND "MemoryOutcome" IS NULL
                  AND "CreatedAt">={since} AND "CreatedAt"<{until}
                  AND "ToolName" IN ('llm_wiki_search','llm_wiki_recall','llm_wiki_read',
                    'llm_wiki_session_corrections','llm_wiki_prepare_progress_report',
                    'llm_wiki_validate_recall_application','llm_wiki_validate_session_corrections',
                    'llm_wiki_validate_capture_completion','llm_wiki_prepare_workflow')
            ), reads AS (
                SELECT "ResponseMode", "CreatedAt" - lag("CreatedAt") OVER
                    (PARTITION BY entry ORDER BY "CreatedAt","Id") AS gap
                FROM audits CROSS JOIN LATERAL jsonb_array_elements_text(ids) r(entry)
                WHERE "ToolName"='llm_wiki_read'
            ), totals AS (
                SELECT "ToolName" AS "Tool", "ResponseMode" AS "Mode", count(*)::int AS "Calls",
                    (count(*) FILTER (WHERE NOT "Succeeded"))::int AS "Unsuccessful",
                    (count(*) FILTER (WHERE "Succeeded" AND "ResultCount"=0 AND
                        "ToolName" IN ('llm_wiki_search','llm_wiki_recall')))::int AS "EmptySearches",
                    sum("ResponseChars") AS "ResponseChars", sum("ElapsedMs") AS "ElapsedMs",
                    CASE WHEN "ToolName"='llm_wiki_read' THEN sum("ResultCount") END AS "ReadEntries"
                FROM audits GROUP BY "ToolName","ResponseMode"
            )
            SELECT totals.*,
                CASE WHEN "Tool"='llm_wiki_read' THEN coalesce("RereadEntriesWithin5Minutes",0) END AS "RereadEntriesWithin5Minutes"
            FROM totals LEFT JOIN (
                SELECT "ResponseMode",
                    count(*) FILTER (WHERE gap <= interval '5 minutes') AS "RereadEntriesWithin5Minutes"
                FROM reads GROUP BY "ResponseMode"
            ) counts ON "Tool"='llm_wiki_read' AND "Mode"="ResponseMode"
            ORDER BY "ResponseChars" DESC, "Tool", "Mode"
            """).ToListAsync();
    }

    internal async Task<string> DeleteMemoryAsync(string user, Guid entryId, DateTime expectedVersion)
    {
        var owner = NormalizeUser(user);
        await using var db = await dbFactory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var versions = await db.Database.SqlQuery<DateTime>($"""
            SELECT "UpdatedAt" AS "Value" FROM "LlmWikiEntries"
            WHERE "OwnerUserName"={owner} AND "Id"={entryId} FOR UPDATE
            """).ToListAsync();
        var outcome = "not_found";
        if (versions.Count == 1)
        {
            outcome = versions[0] == expectedVersion ? "pending_correction" : "stale_version";
            if (outcome == "pending_correction" && !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "LlmWikiCorrectionTurns"
                    WHERE "Owner"={owner} AND "TargetEntryId"={entryId} AND NOT "Verified") AS "Value"
                """).SingleAsync())
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE "LlmWikiCorrectionTurns" SET "EntryId"=NULL, "TargetEntryId"=NULL, "DecisionHash"='', "Category"=''
                    WHERE "Owner"={owner} AND "Verified" AND ("EntryId"={entryId} OR "TargetEntryId"={entryId})
                    """);
                await db.LlmWikiEntries.Where(e => e.OwnerUserName == owner && e.Id == entryId).ExecuteDeleteAsync();
                outcome = "deleted";
            }
        }
        await RecordMemoryActivityAsync(db, owner, "delete", outcome, entryId: versions.Count == 1 ? entryId : null,
            succeeded: outcome == "deleted");
        await transaction.CommitAsync();
        return outcome;
    }
}

public sealed partial class LlmWikiMcpTools
{
    private async Task<T> TrackMemoryRequestAsync<T>(string owner, string operation,
        Func<Task<T>> execute, Guid? turnId = null)
    {
        try
        {
            return await execute();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or McpException)
        {
            var outcome = error.Message switch
            {
                var message when message.StartsWith("CORRECTION_STALE_VERSION:", StringComparison.Ordinal) => "stale_version",
                var message when message.StartsWith("CORRECTION_ACTIVATION_INVALID:", StringComparison.Ordinal) => "invalid_activation",
                "CORRECTION_INTAKE_NOT_FOUND" => "unknown_intake",
                "CORRECTION_TARGET_INVALID_FOR_OWNER_OR_CATEGORY" => "invalid_target",
                "CORRECTION_VERIFIED_PRIVATE_ENTRY_UNAVAILABLE" => "verified_entry_unavailable",
                _ => "rejected"
            };
            var ownedTurn = turnId is Guid turn && (await llmWikiService.GetCorrectionTurnAsync(owner, turn)).Count > 0
                ? turnId : null;
            await llmWikiService.RecordMemoryActivityAsync(owner, operation, outcome, turnId: ownedTurn, succeeded: false);
            throw;
        }
    }

    [McpServerTool(Name = "llm_wiki_memory_activity", ReadOnly = true)]
    [Description("Diagnose this owner's LLM Wiki memory requests using metadata only. Use at the start of Slogs correction or memory reliability work. Compare capture, target choice, verification and failures for each turn. Calls never received by Slogs do not appear.")]
    public async Task<string> MemoryActivityAsync(int limit = 30, Guid? turnId = null, DateTime? sinceUtc = null,
        [Description("Include this owner's aggregate recall, review and workflow diagnostics since sinceUtc (default 7 days, maximum 30). Independent of event limit. Omit turnId. No raw queries or content.")] bool includeUsage = false)
    {
        var owner = RequireUser().UserName;
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        var until = DateTime.UtcNow;
        var since = sinceUtc?.ToUniversalTime() ?? until.AddDays(-7);
        if (includeUsage && turnId.HasValue)
            throw new ArgumentException("USAGE_REQUIRES_OWNER_WINDOW_WITHOUT_TURN");
        if (includeUsage && (since >= until || since < until.AddDays(-30)))
            throw new ArgumentOutOfRangeException(nameof(sinceUtc), "USAGE_WINDOW_MUST_BE_WITHIN_30_DAYS");
        var events = await llmWikiService.GetMemoryActivityAsync(owner, limit, turnId, since);
        if (includeUsage)
        {
            var usage = await llmWikiService.GetToolUsageAsync(owner, since, until);
            return JsonSerializer.Serialize(new { sinceUtc = since, limit, events, usageUntilUtc = until, usage }, SessionJson);
        }
        return JsonSerializer.Serialize(new { sinceUtc = since, limit, events }, SessionJson);
    }

    [McpServerTool(Name = "llm_wiki_delete", Destructive = true)]
    [Description("Permanently delete one exact owned LLM Wiki entry and its stored provenance, attachments, search data and relations. Use only after the user explicitly requests deletion of this entry. Read the current entry first. A deleted correction cannot be replayed through its previous intake.")]
    public async Task<string> DeleteMemoryAsync(Guid entryId,
        [Description("Exact updated timestamp from llm_wiki_read. Read again if stale.")] DateTime expectedVersion)
    {
        var owner = RequireUser().UserName;
        if (entryId == Guid.Empty || expectedVersion == default) throw new ArgumentException("ENTRY_ID_AND_VERSION_REQUIRED");
        var outcome = await llmWikiService.DeleteMemoryAsync(owner, entryId, expectedVersion.ToUniversalTime());
        return JsonSerializer.Serialize(new { deleted = outcome == "deleted", outcome }, SessionJson);
    }
}
