using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Slogs.Data;

// Only an explicitly identified, reusable private rule is retained for recovery.
// Ordinary lookups remain digest-only. Verification clears the recovery copy.
internal static class LlmWikiCorrectionTurns
{
    internal const string CreateTable = """
        CREATE TABLE IF NOT EXISTS "LlmWikiCorrectionTurns" (
            "Owner" text NOT NULL REFERENCES "Users" ("UserName") ON DELETE CASCADE ON UPDATE CASCADE,
            "Turn" uuid NOT NULL, "Key" text NOT NULL, "Category" text NOT NULL,
            "DecisionHash" text NOT NULL, "Verified" boolean NOT NULL, "Automatic" boolean NOT NULL DEFAULT FALSE,
            "EntryId" uuid NULL, "TargetEntryId" uuid NULL, "PendingDecision" text NULL, "RegisteredAt" timestamp with time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
            PRIMARY KEY ("Owner", "Turn", "Key")
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_LlmWikiCorrection_OpenIntake"
        ON "LlmWikiCorrectionTurns" ("Owner", "Key") WHERE "Automatic" AND NOT "Verified";
        CREATE INDEX IF NOT EXISTS "IX_LlmWikiCorrection_VerifiedEntry"
        ON "LlmWikiCorrectionTurns" ("Owner","EntryId") WHERE "Verified" AND "EntryId" IS NOT NULL;
        """;
}

public sealed record LlmWikiCorrectionRow(string Key, string Category, string DecisionHash, bool Verified, DateTime RegisteredAt, Guid? EntryId = null, bool Automatic = false, Guid? TargetEntryId = null, string? PendingDecision = null);
public sealed record LlmWikiCorrectionWrite(Guid TurnId, LlmWikiCorrectionRow Candidate, bool ReplacesCurrentDecision = false);
public sealed record PendingCorrection(Guid TurnId, string CandidateId, string CategoryPath, string? DecisionText, Guid? TargetEntryId, bool Assessed);

public sealed partial class LlmWikiService
{
    public async Task<Guid> OpenMemoryIntakeAsync(string user, string key, string category = "", string? decision = null,
        string operation = "capture")
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        var owner = NormalizeUser(user);
        var proposedTurn = Guid.NewGuid();
        command.CommandText = """
            INSERT INTO "LlmWikiCorrectionTurns" ("Owner","Turn","Key","Category","PendingDecision","DecisionHash","Verified","Automatic")
            VALUES (@owner,@turn,@key,@category,@decision,'',FALSE,TRUE)
            ON CONFLICT ("Owner","Key") WHERE "Automatic" AND NOT "Verified"
            DO UPDATE SET "Key" = EXCLUDED."Key" RETURNING "Turn"
            """;
        command.Parameters.Add(new NpgsqlParameter("owner", owner));
        command.Parameters.Add(new NpgsqlParameter("turn", proposedTurn));
        command.Parameters.Add(new NpgsqlParameter("key", key));
        command.Parameters.Add(new NpgsqlParameter("category", category));
        command.Parameters.Add(new NpgsqlParameter("decision", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)decision ?? DBNull.Value });
        var turn = (Guid)(await command.ExecuteScalarAsync() ?? throw new InvalidOperationException("MEMORY_INTAKE_NOT_REGISTERED"));
        var outcome = turn != proposedTurn ? "intake_reused" : decision is null ? "unclassified" : "captured";
        await RecordMemoryActivityAsync(db, owner, operation, outcome, turn);
        await transaction.CommitAsync();
        return turn;
    }

    public async Task<Guid> OpenProgressIntakeAsync(string user, string key)
    {
        var turn = new Guid(Convert.FromHexString(key[..32]));
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "LlmWikiCorrectionTurns" ("Owner","Turn","Key","Category","DecisionHash","Verified","Automatic")
            VALUES ({NormalizeUser(user)},{turn},{key},'','',FALSE,TRUE)
            ON CONFLICT ("Owner","Turn","Key") DO NOTHING
            """);
        return turn;
    }

    public async Task<List<PendingCorrection>> PendingCorrectionsAsync(string user, int limit, bool durableOnly = false)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = """
            SELECT "Turn","Key","Category","PendingDecision","TargetEntryId","DecisionHash" <> '' FROM "LlmWikiCorrectionTurns"
            WHERE "Owner" = @owner AND NOT "Verified" AND (NOT @durable OR "Category" <> '')
            ORDER BY ("PendingDecision" IS NOT NULL) DESC,("Category" <> '') DESC,"RegisteredAt","Turn","Key" LIMIT @limit
            """;
        command.Parameters.Add(new NpgsqlParameter("owner", NormalizeUser(user)));
        command.Parameters.Add(new NpgsqlParameter("limit", limit));
        command.Parameters.Add(new NpgsqlParameter("durable", durableOnly));
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<PendingCorrection>();
        while (await reader.ReadAsync()) rows.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.GetBoolean(5)));
        return rows;
    }

    public async Task StageCorrectionAsync(string user, Guid turn, string key, string category, string decision)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var owner = NormalizeUser(user);
        var affected = await db.Database.ExecuteSqlAsync($"""
            UPDATE "LlmWikiCorrectionTurns" SET "Category"={category},"PendingDecision"={decision}
            WHERE "Owner"={owner} AND "Turn"={turn} AND "Key"={key} AND NOT "Verified"
              AND ("Category"='' OR "Category"={category})
              AND ("PendingDecision" IS NULL OR "PendingDecision"={decision})
              AND ("DecisionHash"='' OR "DecisionHash"={LlmWikiMcpTools.DecisionHash(decision)})
            """);
        if (affected != 1) throw new InvalidOperationException("CORRECTION_INTAKE_CHANGED");
        await RecordMemoryActivityAsync(db, owner, "capture", "staged", turn);
        await transaction.CommitAsync();
    }

    public async Task AssessCorrectionAsync(string user, Guid turn, string key, string category, string decision, Guid? targetEntryId = null)
    {
        var owner = NormalizeUser(user);
        var hash = LlmWikiMcpTools.DecisionHash(decision);
        await using var db = await dbFactory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (targetEntryId is Guid target)
        {
            var authorized = await db.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value" FROM "LlmWikiEntries"
                WHERE "OwnerUserName"={owner} AND "Id"={target} AND NOT "IsPublic" AND "CategoryPath"={category}
                FOR UPDATE
                """).ToListAsync();
            if (authorized.Count != 1) throw new ArgumentException("CORRECTION_TARGET_INVALID_FOR_OWNER_OR_CATEGORY");
        }
        // A conflicting retry cannot erase a pending decision or change its target.
        var affected = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "LlmWikiCorrectionTurns" ("Owner","Turn","Key","Category","DecisionHash","Verified","TargetEntryId","PendingDecision")
            VALUES ({owner},{turn},{key},{category},{hash},FALSE,{targetEntryId},{decision})
            ON CONFLICT ("Owner","Turn","Key") DO UPDATE SET "Category" = EXCLUDED."Category","DecisionHash" = EXCLUDED."DecisionHash","TargetEntryId" = EXCLUDED."TargetEntryId",
                "PendingDecision" = CASE WHEN "LlmWikiCorrectionTurns"."Verified" THEN NULL ELSE EXCLUDED."PendingDecision" END
            WHERE (NOT "LlmWikiCorrectionTurns"."Verified" AND "LlmWikiCorrectionTurns"."DecisionHash" = ''
               AND ("LlmWikiCorrectionTurns"."Category" = '' OR "LlmWikiCorrectionTurns"."Category" = EXCLUDED."Category")
               AND ("LlmWikiCorrectionTurns"."PendingDecision" IS NULL OR "LlmWikiCorrectionTurns"."PendingDecision" = EXCLUDED."PendingDecision"))
               OR ("LlmWikiCorrectionTurns"."Category" = EXCLUDED."Category"
               AND "LlmWikiCorrectionTurns"."DecisionHash" = EXCLUDED."DecisionHash"
               AND "LlmWikiCorrectionTurns"."TargetEntryId" IS NOT DISTINCT FROM EXCLUDED."TargetEntryId")
            """);
        if (affected != 1) throw new InvalidOperationException("CORRECTION_TARGET_CHANGED");
        await RecordMemoryActivityAsync(db, owner, "assess_correction", "assessed", turn, targetEntryId);
        await transaction.CommitAsync();
    }

    public async Task<List<LlmWikiCorrectionRow>> GetCorrectionTurnAsync(string user, Guid turn)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = """
            SELECT "Key","Category","DecisionHash","Verified","RegisteredAt","EntryId","Automatic","TargetEntryId","PendingDecision" FROM "LlmWikiCorrectionTurns"
            WHERE "Owner" = @owner AND "Turn" = @turn ORDER BY "Key"
            """;
        command.Parameters.Add(new NpgsqlParameter("owner", NormalizeUser(user)));
        command.Parameters.Add(new NpgsqlParameter("turn", turn));
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<LlmWikiCorrectionRow>();
        while (await reader.ReadAsync())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), reader.GetDateTime(4), reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.GetBoolean(6), reader.IsDBNull(7) ? null : reader.GetGuid(7), reader.IsDBNull(8) ? null : reader.GetString(8)));
        return rows;
    }

    // Called inside the same transaction as the wiki write and provenance update.
    private static async Task<DateTime> GetMemoryWriteTimeAsync(
        SlogsDbContext db, LlmWikiCorrectionWrite? correction, CancellationToken cancellationToken)
    {
        if (correction is null) return DateTime.UtcNow;
        // The database also timestamps intake, so the provenance check compares one clock.
        return await db.Database.SqlQuery<DateTime>($"""SELECT clock_timestamp() AS "Value" """)
            .SingleAsync(cancellationToken);
    }

    private static async Task CompleteCorrectionWriteAsync(SlogsDbContext db, LlmWikiEntryRecord expected,
        LlmWikiCorrectionWrite correction, string action, CancellationToken cancellationToken)
    {
        var row = correction.Candidate;
        var saved = await db.LlmWikiEntries.AsNoTracking().Include(e => e.Sources)
            .SingleAsync(e => e.OwnerUserName == expected.OwnerUserName && e.Id == expected.Id, cancellationToken);
        var entry = ToEntryResponse(saved);
        var reuse = action == "reuse";
        var candidate = new SlogsMemoryCaptureCandidate(row.Key, action, Eligible: true, ScopeAuthorized: true, Sensitive: false,
            CaptureChecked: true, RelatedFound: row.TargetEntryId.HasValue, RelatedRead: row.TargetEntryId.HasValue,
            EntryId: expected.Id, WriteTool: "llm_wiki_" + action, WriteSucceeded: !reuse, ExistingContentMatches: reuse,
            ReadbackVerified: true, ReadbackEntryId: entry.Id, ExpectedContentSha256: SlogsMemoryCaptureCompletionContract.ContentHash(ToEntryResponse(expected)),
            WrittenAfterUtc: row.RegisteredAt) { DecisionText = row.PendingDecision };
        var errors = SlogsMemoryCaptureCompletionContract.ValidateState(candidate)
            .Concat(SlogsMemoryCaptureCompletionContract.ValidateStoredEntry(candidate, entry)).ToList();
        if (LlmWikiMcpTools.CheckCorrectionEvidence(row, candidate, entry) is { } error) errors.Add(error);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(", ", errors));
        var affected = await db.Database.ExecuteSqlAsync($"""
            UPDATE "LlmWikiCorrectionTurns" SET "Verified"=TRUE, "EntryId"={entry.Id}, "PendingDecision"=NULL
            WHERE "Owner"={expected.OwnerUserName} AND "Turn"={correction.TurnId} AND "Key"={row.Key}
              AND NOT "Verified" AND "Category"={row.Category} AND "DecisionHash"={row.DecisionHash}
              AND "TargetEntryId" IS NOT DISTINCT FROM {row.TargetEntryId}
            """, cancellationToken);
        if (affected != 1) throw new InvalidOperationException("CORRECTION_INTAKE_CHANGED: retry using the same intake IDs");
        await RecordMemoryActivityAsync(db, saved.OwnerUserName, "commit_correction", "verified", correction.TurnId,
            entry.Id, cancellationToken: cancellationToken);
    }

    public async Task VerifyCorrectionsAsync(string user, Guid turn,
        IReadOnlyList<LlmWikiCorrectionRow> tracked, IReadOnlyList<SlogsMemoryCaptureCandidate> candidates)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var owner = NormalizeUser(user);
        foreach (var row in tracked.Where(r => !r.Verified))
        {
            var candidate = candidates.Single(c => c.Id == row.Key);
            var withdrawn = candidate.Reason == SlogsMemoryCaptureCompletionContract.UserWithdrawn;
            var entryId = candidate.Action == "skip" ? null : candidate.EntryId;
            if (entryId is Guid expectedId)
            {
                var authorized = await db.Database.SqlQuery<Guid>($"""
                    SELECT "Id" AS "Value" FROM "LlmWikiEntries"
                    WHERE "OwnerUserName"={owner} AND "Id"={expectedId} AND NOT "IsPublic"
                    FOR UPDATE
                    """).ToListAsync();
                if (authorized.Count != 1) throw new InvalidOperationException("CORRECTION_VERIFIED_PRIVATE_ENTRY_UNAVAILABLE");
            }
            var affected = await db.Database.ExecuteSqlAsync($"""
            UPDATE "LlmWikiCorrectionTurns" SET "Verified" = TRUE, "EntryId" = {entryId}, "PendingDecision" = NULL
            WHERE "Owner" = {owner} AND "Turn" = {turn} AND "Key" = {row.Key}
                AND (NOT "Verified" OR "EntryId" IS NOT DISTINCT FROM {entryId}) AND "DecisionHash" = {row.DecisionHash} AND "Category" = {row.Category}
                AND (NOT {withdrawn} OR (NOT "Verified" AND "EntryId" IS NULL AND "PendingDecision" = {candidate.DecisionText}))
            """);
            if (affected != 1) throw new InvalidOperationException("CORRECTION_INTAKE_CHANGED");
            await RecordMemoryActivityAsync(db, owner, "validate_capture_completion",
                withdrawn ? "withdrawn" : entryId is null ? "skipped" : "verified", turn, entryId);
        }
        await transaction.CommitAsync();
    }
}
