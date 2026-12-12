using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using Npgsql;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class LlmWikiMemoryActivityTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string ConnectionVariable = "SLOGS_MEMORY_ACTIVITY_TEST_DATABASE";
    private const string Category = "tests/memory/activity";
    private const string OriginalRule = "Use the original synthetic decision in this fixture.";
    private const string RevisedRule = "Use the revised synthetic decision when the fixture changes.";
    private const string Activation = """
        {"useWhen":"When exercising the synthetic fixture","avoidWhen":"For actual memories","scope":"Fixture only"}
        """;

    [MemoryDatabaseFact]
    public async Task AuditDistinguishesPolicyVerdictsAndOmitsRawInputs()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable)!);
        Assert.Equal("127.0.0.1", connection.Host);
        Assert.Equal("slogs_memory_activity_test", connection.Database);
        await using var services = new ServiceCollection()
            .AddDbContextFactory<SlogsDbContext>(options => options.UseNpgsql(connection.ConnectionString))
            .BuildServiceProvider();
        await SlogsDbInitializer.InitializeAsync(services);
        var factory = services.GetRequiredService<IDbContextFactory<SlogsDbContext>>();
        var service = new LlmWikiService(factory, new TestEmbedding());
        var user = "audit-" + Guid.NewGuid().ToString("N");
        var owner = Tools(user, service);
        const string privateInput = "synthetic-private-read-input";

        Assert.Contains("MCP 검사 결과를 로그로 확인하기", await owner.GetPolicyDocument("workflow"));
        await Assert.ThrowsAsync<ArgumentException>(() => owner.GetPolicyDocument(privateInput));
        Assert.Contains("\"passed\":true", await owner.ValidateSessionCorrectionsAsync("[]"));
        Assert.Contains("SESSION_REVIEW_INVALID", await owner.ValidateSessionCorrectionsAsync("{"));
        Assert.Contains("\"accepted\":false", await owner.PrepareWorkflowAsync("{}"));
        var unknownTurn = Guid.NewGuid();
        Assert.Contains("\"passed\":false", await owner.CheckCorrectionTurnAsync(unknownTurn));
        await owner.ReadAsync(privateInput);

        await using var db = await factory.CreateDbContextAsync();
        var rows = await db.Database.SqlQuery<AuditRow>($"""
            SELECT "ToolName", "Succeeded", "ResultCount", "QueryHash", "QueryPreview", "MemoryOutcome", "MemoryTurnId"
            FROM "LlmWikiMcpAudits" WHERE "OwnerUserName"={user}
            """).ToListAsync();
        Assert.Equal(7, rows.Count);
        Assert.All(rows, row => Assert.Empty(row.QueryPreview));
        foreach (var tool in new[] { "llm_wiki_policy_document", "llm_wiki_validate_session_corrections" })
        {
            Assert.Single(rows, row => row.ToolName == tool && row.Succeeded && row.ResultCount == 1);
            Assert.Single(rows, row => row.ToolName == tool && !row.Succeeded && row.ResultCount == 0);
        }
        Assert.False(Assert.Single(rows, row => row.ToolName == "llm_wiki_prepare_workflow").Succeeded);
        var turn = Assert.Single(rows, row => row.ToolName == "llm_wiki_check_correction_turn");
        Assert.False(turn.Succeeded);
        Assert.Equal("unknown_intake", turn.MemoryOutcome);
        Assert.Null(turn.MemoryTurnId);
        var read = Assert.Single(rows, row => row.ToolName == "llm_wiki_read");
        Assert.Equal(64, read.QueryHash.Length);

        var diagnosticOwner = "diagnostic-" + Guid.NewGuid().ToString("N");
        var otherOwner = "other-" + Guid.NewGuid().ToString("N");
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Slogs:LlmWikiAudit:DiagnosticOwner"] = diagnosticOwner }).Build();
        var diagnosticService = new LlmWikiService(factory, new TestEmbedding(), configuration: config);
        var diagnosticTools = Tools(diagnosticOwner, diagnosticService);
        var otherTools = Tools(otherOwner, diagnosticService);
        const string diagnosticInput = "synthetic-original-input";
        await diagnosticTools.ReadAsync(diagnosticInput);
        await otherTools.ReadAsync(diagnosticInput);
        await diagnosticTools.SearchAsync(diagnosticInput);
        await otherTools.SearchAsync(diagnosticInput);
        await diagnosticTools.ReadAsync("slogs_mcp_" + "synthetic-fixture");

        var diagnosticRows = await db.Database.SqlQuery<AuditRow>($"""
            SELECT "ToolName", "Succeeded", "ResultCount", "QueryHash", "QueryPreview", "MemoryOutcome", "MemoryTurnId"
            FROM "LlmWikiMcpAudits" WHERE "OwnerUserName"={diagnosticOwner}
            """).ToListAsync();
        Assert.Equal(3, diagnosticRows.Count);
        Assert.Single(diagnosticRows, row => row.ToolName == "llm_wiki_search" && row.QueryPreview == diagnosticInput);
        Assert.Single(diagnosticRows, row => row.ToolName == "llm_wiki_read" && row.QueryPreview == diagnosticInput);
        Assert.Single(diagnosticRows, row => row.ToolName == "llm_wiki_read" && row.QueryPreview == "" && row.QueryHash == "");
        var otherRows = await db.Database.SqlQuery<AuditRow>($"""
            SELECT "ToolName", "Succeeded", "ResultCount", "QueryHash", "QueryPreview", "MemoryOutcome", "MemoryTurnId"
            FROM "LlmWikiMcpAudits" WHERE "OwnerUserName"={otherOwner}
            """).ToListAsync();
        Assert.Equal(2, otherRows.Count);
        Assert.All(otherRows, row =>
        {
            Assert.Empty(row.QueryPreview);
            Assert.Equal(64, row.QueryHash.Length);
        });
    }

    private sealed record AuditRow(string ToolName, bool Succeeded, int ResultCount, string QueryHash,
        string QueryPreview, string? MemoryOutcome, Guid? MemoryTurnId);

    [MemoryDatabaseFact]
    public async Task SessionRefreshAndCompactViewsPreserveCoverageVerdictsAndOwnerBoundaries()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable)!);
        Assert.Equal("127.0.0.1", connection.Host);
        Assert.Equal("slogs_memory_activity_test", connection.Database);
        await using var services = new ServiceCollection()
            .AddDbContextFactory<SlogsDbContext>(options => options.UseNpgsql(connection.ConnectionString))
            .BuildServiceProvider();
        await SlogsDbInitializer.InitializeAsync(services);
        var factory = services.GetRequiredService<IDbContextFactory<SlogsDbContext>>();
        var service = new LlmWikiService(factory, new TestEmbedding());
        var owner = Tools("alex", service, new(factory));
        var other = Tools("lee", service);
        var category = "tests/index/" + Guid.NewGuid().ToString("N");
        var prompt = LlmWikiActivationProfile.Apply("synthetic", new("test", "live", "fixture"));
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.ExecuteSqlAsync($"""
            WITH entries AS (
                INSERT INTO "LlmWikiEntries" ("Id","OwnerUserName","Slug","Title","Summary","Content",
                    "SourcePrompt","CategoryPath","CategoryDepth","TagsJson","CreatedAt","UpdatedAt","AccessCount","IsPublic")
                SELECT gen_random_uuid(),'alex',gen_random_uuid()::text,'Example ' || n,'',repeat('private-body',30),
                    CASE WHEN n=1 THEN '' ELSE {prompt} END,{category},3,'[]',now(),now(),0,n=291
                FROM generate_series(1,291) n RETURNING "Id")
            INSERT INTO "LlmWikiCorrectionTurns" ("Owner","Turn","Key","Category","DecisionHash","Verified","EntryId")
                SELECT 'alex',gen_random_uuid(),"Id"::text,{category},'synthetic',true,"Id" FROM entries
            """);
        var since = DateTime.UtcNow.AddSeconds(-1);
        async Task<(List<SessionCorrection> Rules, int Calls, int Chars, string Revision)> Scan(bool index)
        {
            var rules = new List<SessionCorrection>();
            int calls = 0, chars = 0;
            Guid? cursor = null;
            string? revision = null;
            do
            {
                Assert.True(++calls <= 25);
                var response = await owner.SessionCorrectionsAsync(cursor, category, index, revision);
                chars += response.Length;
                using var page = JsonDocument.Parse(response);
                var root = page.RootElement;
                Assert.False(root.GetProperty("unchanged").GetBoolean());
                revision ??= root.GetProperty("revision").GetString()!;
                Assert.Equal(revision, root.GetProperty("revision").GetString());
                rules.AddRange(root.GetProperty("rules").Deserialize<SessionCorrection[]>(JsonSerializerOptions.Web)!);
                cursor = root.GetProperty("nextAfter").Deserialize<Guid?>();
            } while (cursor.HasValue);
            return (rules, calls, chars, revision);
        }
        var full = await Scan(false);
        var index = await Scan(true);
        Assert.Equal(290, full.Rules.Select(r => r.EntryId).Distinct().Count());
        Assert.Equal(25, full.Calls);
        Assert.Equal(7, index.Calls);
        Assert.Equal(full.Rules.Select(r => r with { FullReadRequired = true, CurrentContent = null }), index.Rules);
        Assert.Single(index.Rules, r => r.Activation is null);
        Assert.True(index.Chars < full.Chars);
        Assert.Contains("private-body", await owner.ReadAsync(index.Rules[0].EntryId.ToString()));
        Assert.DoesNotContain("private-body", await other.ReadAsync(index.Rules[0].EntryId.ToString()));
        Assert.Contains("\"rules\":[]", await other.SessionCorrectionsAsync(categoryPath: category, indexOnly: true));

        var time = DateTimeOffset.UtcNow;
        var evidence = new SlogsProgressEvidenceSnapshot("review", 1, 2, "fixture:review", "confirmed");
        var draft = new SlogsProgressReportDraft("progress", ["review"], [evidence],
            [new("checks", "검사", ["review"], "결과 확인")], [], "검사 중", "대조", false, "long-goal-report",
            "slogs-llm-wiki", false, null)
        {
            Details = new("항목", "통과한 검사 수", [new("checks", "partial", "입력 검사", "fixture:review", time)],
                [new("review", "입력 확인", "건", "running", "전체 입력", evidence, time)], [])
        };
        var json = JsonSerializer.Serialize(draft);
        var original = await owner.PrepareProgressReportAsync(json);
        var compact = await owner.PrepareProgressReportAsync(json, displayOnly: true);
        using var first = JsonDocument.Parse(original);
        using var second = JsonDocument.Parse(compact);
        Assert.True(first.RootElement.GetProperty("accepted").GetBoolean(), original);
        Assert.True(second.RootElement.GetProperty("accepted").GetBoolean(), compact);
        Assert.Equal(first.RootElement.GetProperty("report").GetProperty("renderedReportText").GetString(),
            second.RootElement.GetProperty("report").GetProperty("renderedReportText").GetString());
        Assert.True(compact.Length < original.Length);
        Assert.DoesNotContain("fixture:review", compact);
        Assert.Equal(await owner.PrepareProgressReportAsync("{}"), await owner.PrepareProgressReportAsync("{}", displayOnly: true));
        var final = JsonSerializer.Serialize(draft with { Event = "final" });
        Assert.Contains("SESSION_RULE_MISSING", await owner.PrepareProgressReportAsync(final, displayOnly: true));
        var correction = JsonSerializer.Serialize(draft with { Event = "correction" });
        using var intake = JsonDocument.Parse(await owner.PrepareProgressReportAsync(correction));
        using var same = JsonDocument.Parse(await owner.PrepareProgressReportAsync(correction, displayOnly: true));
        Assert.Equal(intake.RootElement.GetProperty("correctionIntake").GetRawText(),
            same.RootElement.GetProperty("correctionIntake").GetRawText());
        var activity = await owner.MemoryActivityAsync(limit: 1, sinceUtc: since, includeUsage: true);
        Assert.DoesNotContain("private-body", activity);
        Assert.DoesNotContain(category, activity);
        using var document = JsonDocument.Parse(activity);
        var usage = document.RootElement.GetProperty("usage").EnumerateArray().ToArray();
        var pages = Assert.Single(usage, x => x.GetProperty("mode").GetString() == "private correction index");
        Assert.Equal(7, pages.GetProperty("calls").GetInt32());
        Assert.Equal(index.Chars, pages.GetProperty("responseChars").GetInt64());
        Assert.All(usage, x => Assert.Equal(0, x.GetProperty("emptySearches").GetInt32()));
        Assert.Equal(3, usage.Sum(x => x.GetProperty("unsuccessful").GetInt32()));
        Assert.DoesNotContain("usageUntilUtc", await owner.MemoryActivityAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => owner.MemoryActivityAsync(turnId: Guid.NewGuid(), includeUsage: true));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => owner.MemoryActivityAsync(sinceUtc: time.UtcDateTime.AddDays(-31), includeUsage: true));
        output.WriteLine($"290 rules: {full.Calls} calls/{full.Chars} chars -> {index.Calls} calls/{index.Chars} chars. Report: {original.Length} -> {compact.Length} chars.");

        // Reuse only a complete index. Pending work is independent of the stored
        // rules. A refreshed view must not make an unfinished correction disappear.
        var candidate = Guid.NewGuid().ToString("N");
        var turn = await service.OpenMemoryIntakeAsync("alex", candidate, category, RevisedRule);
        using var refresh = JsonDocument.Parse(await owner.SessionCorrectionsAsync(
            categoryPath: category, indexOnly: true, knownRevision: index.Revision));
        Assert.True(refresh.RootElement.GetProperty("unchanged").GetBoolean());
        Assert.Empty(refresh.RootElement.GetProperty("rules").EnumerateArray());
        Assert.Contains(turn.ToString(), refresh.RootElement.GetProperty("pendingCorrections").GetRawText());
        Assert.Contains("SESSION_CORRECTION_UNFINISHED", await owner.ValidateSessionCorrectionsAsync("[]"));
        var cursor = index.Rules[47].EntryId;
        var last = index.Rules[^1];
        var commit = await owner.CommitCorrectionAsync(turn, candidate, last.EntryId, last.Version, retainedContent: "");
        Assert.Contains("\"turnComplete\":true", commit);
        await Assert.ThrowsAsync<ArgumentException>(() => owner.SessionCorrectionsAsync(cursor, category, true, index.Revision));
        await Assert.ThrowsAsync<ArgumentException>(() => other.SessionCorrectionsAsync(cursor, category));
        await Assert.ThrowsAsync<ArgumentException>(() => owner.SessionCorrectionsAsync(cursor, category + "/other"));
        await Assert.ThrowsAsync<ArgumentException>(() => owner.SessionCorrectionsAsync(knownRevision: "bad"));
        using var changed = JsonDocument.Parse(await owner.SessionCorrectionsAsync(categoryPath: category, knownRevision: index.Revision));
        Assert.False(changed.RootElement.GetProperty("unchanged").GetBoolean());
        Assert.NotEqual(index.Revision, changed.RootElement.GetProperty("revision").GetString());
        var newest = changed.RootElement.GetProperty("rules")[0];
        Assert.Equal(last.EntryId, newest.GetProperty("entryId").GetGuid());
        Assert.Equal(RevisedRule, newest.GetProperty("currentContent").GetString());
        var instructions = await owner.GetInstructions();
        var privatePage = Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(instructions.Content[1]);
        using var startup = JsonDocument.Parse(privatePage.Text!);
        Assert.Equal(last.EntryId, startup.RootElement.GetProperty("rules")[0].GetProperty("entryId").GetGuid());
        Assert.DoesNotContain(RevisedRule, Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(instructions.Content[0]).Text!);
        using var foreign = JsonDocument.Parse(await other.SessionCorrectionsAsync(categoryPath: category, knownRevision: index.Revision));
        Assert.False(foreign.RootElement.GetProperty("unchanged").GetBoolean());
        Assert.Empty(foreign.RootElement.GetProperty("rules").EnumerateArray());
        output.WriteLine("Unchanged complete index: 7 calls -> 1. Revised rule: position 290 -> 1.");

        // Confirming the same decision in a *new* intake reuses the stored entry.
        // Its version remains identical but the next session must see this signal.
        var revision = changed.RootElement.GetProperty("revision").GetString();
        var version = newest.GetProperty("version").GetDateTime();
        var nextRule = index.Rules[^2];
        var nextKey = Guid.NewGuid().ToString("N");
        var nextTurn = await service.OpenMemoryIntakeAsync("alex", nextKey, category, OriginalRule);
        await owner.CommitCorrectionAsync(nextTurn, nextKey, nextRule.EntryId, nextRule.Version, retainedContent: "");
        using var before = JsonDocument.Parse(await owner.SessionCorrectionsAsync(categoryPath: category, knownRevision: revision));
        Assert.Equal(nextRule.EntryId, before.RootElement.GetProperty("rules")[0].GetProperty("entryId").GetGuid());
        var known = before.RootElement.GetProperty("revision").GetString();
        var repeat = await service.OpenMemoryIntakeAsync("alex", candidate, category, RevisedRule);
        Assert.NotEqual(turn, repeat);
        using var confirmed = JsonDocument.Parse(await owner.CommitCorrectionAsync(repeat, candidate, last.EntryId, version));
        Assert.Equal(version, confirmed.RootElement.GetProperty("version").GetDateTime());
        var events = await owner.MemoryActivityAsync(turnId: repeat);
        Assert.Contains("reused", events);
        Assert.Contains("verified", events);
        using var after = JsonDocument.Parse(await owner.SessionCorrectionsAsync(categoryPath: category, indexOnly: true, knownRevision: known));
        Assert.False(after.RootElement.GetProperty("unchanged").GetBoolean());
        var repeated = after.RootElement.GetProperty("rules")[0];
        Assert.Equal(last.EntryId, repeated.GetProperty("entryId").GetGuid());
        Assert.True(repeated.GetProperty("repeatedDecision").GetBoolean());
        Assert.False(after.RootElement.GetProperty("rules")[1].TryGetProperty("repeatedDecision", out _));
        Assert.DoesNotContain(RevisedRule, after.RootElement.GetRawText());
        await owner.CommitCorrectionAsync(repeat, candidate);
        using var replay = JsonDocument.Parse(await owner.SessionCorrectionsAsync(categoryPath: category, indexOnly: true,
            knownRevision: after.RootElement.GetProperty("revision").GetString()));
        Assert.True(replay.RootElement.GetProperty("unchanged").GetBoolean());
        output.WriteLine("New intake for the same decision: preserved version, surfaced first. Same intake replay: unchanged.");

        await VerifyBatchReadAsync(service, owner, other, db, index.Rules.TakeLast(8).Reverse().Select(r => r.EntryId).ToArray());
    }

    private async Task VerifyBatchReadAsync(LlmWikiService service, LlmWikiMcpTools owner, LlmWikiMcpTools other,
        SlogsDbContext db, Guid[] ids)
    {
        var file = await service.AddAttachmentAsync("alex", ids[0], new("note.txt", "SGVsbG8=", "Read the example",
            new("Example", "Text", "No changes", "Verified the sample text", true, true)));
        var originals = new List<string>();
        foreach (var id in ids) originals.Add(await owner.ReadAsync(id.ToString()));
        Assert.Contains(file!.Id.ToString(), originals[0]);
        var first = ids[0].ToString();
        var start = DateTime.UtcNow;
        using var batch = JsonDocument.Parse(await owner.ReadAsync(first, additionalEntryIds: ids[1..]));
        Assert.True(batch.RootElement.GetProperty("complete").GetBoolean());
        var documents = batch.RootElement.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(ids, documents.Select(e => e.GetProperty("entryId").GetGuid()));
        Assert.Equal(originals, documents.Select(e => e.GetProperty("markdown").GetString()));
        var count = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM "LlmWikiMcpAudits" WHERE "OwnerUserName"='alex'
                AND "CreatedAt">={start} AND "ToolName"='llm_wiki_read' AND "ResultCount"=8 AND "Succeeded"
            """).SingleAsync();
        Assert.Equal(1, count);
        using var inaccessible = JsonDocument.Parse(await other.ReadAsync(first, additionalEntryIds: ids[1..]));
        Assert.False(inaccessible.RootElement.GetProperty("complete").GetBoolean());
        Assert.Empty(inaccessible.RootElement.GetProperty("entries").EnumerateArray());
        Assert.DoesNotContain(file.Id.ToString(), inaccessible.RootElement.GetRawText());
        var missing = Guid.NewGuid();
        using var partial = JsonDocument.Parse(await owner.ReadAsync(ids[^1].ToString(), additionalEntryIds: [missing]));
        Assert.False(partial.RootElement.GetProperty("complete").GetBoolean());
        Assert.Equal(missing, Assert.Single(partial.RootElement.GetProperty("missingEntryIds").EnumerateArray()).GetGuid());
        using var counts = JsonDocument.Parse(await owner.MemoryActivityAsync(limit: 1, sinceUtc: start, includeUsage: true));
        var reads = Assert.Single(counts.RootElement.GetProperty("usage").EnumerateArray(),
            row => row.GetProperty("mode").GetString() == "current entries without provenance");
        Assert.Equal(2, reads.GetProperty("calls").GetInt32());
        Assert.Equal(1, reads.GetProperty("unsuccessful").GetInt32());
        Assert.Equal(9, reads.GetProperty("readEntries").GetInt64());
        Assert.Equal(1, reads.GetProperty("rereadEntriesWithin5Minutes").GetInt64());
        Assert.DoesNotContain(first, reads.GetRawText());
        Assert.DoesNotContain(missing.ToString(), reads.GetRawText());
        using var otherCounts = JsonDocument.Parse(await other.MemoryActivityAsync(limit: 1, sinceUtc: start, includeUsage: true));
        Assert.Equal(0, Assert.Single(otherCounts.RootElement.GetProperty("usage").EnumerateArray())
            .GetProperty("readEntries").GetInt64());
        await Assert.ThrowsAsync<ArgumentException>(() => owner.ReadAsync(first, additionalEntryIds: [ids[0]]));
        await Assert.ThrowsAsync<ArgumentException>(() => owner.ReadAsync(first, additionalEntryIds: [Guid.Empty]));
        await Assert.ThrowsAsync<ArgumentException>(() => owner.ReadAsync(first, additionalEntryIds: [.. ids[1..], missing]));
        await Assert.ThrowsAsync<ArgumentException>(() => owner.ReadAsync(first, includeProvenance: true, additionalEntryIds: [ids[1]]));
        output.WriteLine("Current entry reads: 8 calls -> 1. All Markdown, hashes and attachment metadata match.");
    }
    [MemoryDatabaseFact]
    public async Task RecentPagesKeepAnOwnerAndCategoryScopedOrder()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable)!);
        Assert.Equal("127.0.0.1", connection.Host);
        Assert.Equal("slogs_memory_activity_test", connection.Database);
        await using var services = new ServiceCollection()
            .AddDbContextFactory<SlogsDbContext>(options => options.UseNpgsql(connection.ConnectionString))
            .BuildServiceProvider();
        await SlogsDbInitializer.InitializeAsync(services);
        var factory = services.GetRequiredService<IDbContextFactory<SlogsDbContext>>();
        var service = new LlmWikiService(factory, new TestEmbedding());
        var category = $"tests/recent/{Guid.NewGuid():N}";
        const string ownerName = "devin";
        var owner = Tools(ownerName, service);
        var other = Tools("jane", service);
        var visible = new List<LlmWikiEntryResponse>();
        for (var index = 0; index < 3; index++)
            visible.Add(await service.RememberAsync(ownerName, new LlmWikiRememberRequest($"Recent memory {index}", null, null, null, category + "/child")));
        var outside = await service.RememberAsync(ownerName, new LlmWikiRememberRequest("Other category", null, null, null, category + "-outside"));
        var privateOther = await service.RememberAsync("jane", new LlmWikiRememberRequest("Another owner's memory", null, null, null, category));
        var ids = visible.Select(entry => entry.Id).ToArray();
        await using var db = await factory.CreateDbContextAsync();
        var timestamp = new DateTime(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);
        await db.LlmWikiEntries.Where(entry => ids.Contains(entry.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.UpdatedAt, timestamp));

        var first = await owner.RecentAsync(2, category);
        var last = await owner.RecentAsync(2, category, offset: 2);
        Assert.Contains("- nextOffset: 2", first);
        Assert.Contains("- nextOffset: none", last);
        var expected = ids.Order().ToArray();
        Assert.Contains(expected[0].ToString(), first);
        Assert.Contains(expected[1].ToString(), first);
        Assert.DoesNotContain(expected[2].ToString(), first);
        Assert.DoesNotContain(expected[0].ToString(), last);
        Assert.DoesNotContain(expected[1].ToString(), last);
        Assert.Contains(expected[2].ToString(), last);
        Assert.DoesNotContain(outside.Id.ToString(), first + last);
        Assert.DoesNotContain(privateOther.Id.ToString(), first + last);
        Assert.DoesNotContain(expected[0].ToString(), await other.RecentAsync(2, category));
        Assert.Contains("- recallCandidates: 0", await owner.RecentAsync(2, category, offset: 3));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => owner.RecentAsync(offset: -1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => owner.RecentAsync(offset: 10_001));
    }

    [MemoryDatabaseFact]
    public async Task CorrectionAndDeletionAreCorrelatedPrivateAndVersioned()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable)!);
        Assert.Equal("127.0.0.1", connection.Host);
        Assert.Equal("slogs_memory_activity_test", connection.Database);
        await using var services = new ServiceCollection()
            .AddDbContextFactory<SlogsDbContext>(options => options.UseNpgsql(connection.ConnectionString))
            .BuildServiceProvider();
        await SlogsDbInitializer.InitializeAsync(services);
        var factory = services.GetRequiredService<IDbContextFactory<SlogsDbContext>>();
        var service = new LlmWikiService(factory, new TestEmbedding());
        var owner = Tools("devin", service);
        var other = Tools("jane", service);

        const string searchText = "synthetic-query-for-private-recall";
        const string relatedLookupText = "synthetic-ordinary-discovery";
        const string lookupProbe = "synthetic-retrieval-warning-probe";
        var discovery = await owner.FindRelatedAsync(relatedLookupText, trackIntake: false);
        Assert.DoesNotContain("## Private memory intake", discovery);
        Assert.Empty(await service.PendingCorrectionsAsync("devin", 10, true));
        var legacyLookup = await owner.FindRelatedAsync(relatedLookupText);
        var legacy = Assert.Single(await service.PendingCorrectionsAsync("devin", 100),
            row => row.CandidateId == LlmWikiMcpTools.DecisionHash(relatedLookupText));
        Assert.Contains(legacy.TurnId.ToString(), legacyLookup);
        Assert.Null(legacy.DecisionText);
        foreach (var response in new[] { await owner.SearchAsync(lookupProbe), await owner.RecallAsync(lookupProbe), await owner.RecentAsync() })
            Assert.DoesNotContain("llm_wiki_pending_corrections", response);
        Assert.Equal(legacy, Assert.Single(await service.PendingCorrectionsAsync("devin", 100)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            owner.FindRelatedAsync(relatedLookupText, turnId: legacy.TurnId, trackIntake: false));
        var excluded = new SlogsMemoryCaptureCandidate(legacy.CandidateId, "skip", false, true, false, Reason: "non-durable");
        var legacyReport = new SlogsMemoryCaptureCompletionReport([excluded]);
        Assert.Contains("\"passed\":true", await owner.ValidateCaptureCompletionAsync(JsonSerializer.Serialize(legacyReport)));

        var noSearchInput = await Assert.ThrowsAsync<McpException>(() => owner.CaptureAsync());
        Assert.Contains("CAPTURE_PROMPT_REQUIRED", noSearchInput.Message);
        Assert.Empty(await service.PendingCorrectionsAsync("devin", 10, true));
        var captured = await owner.CaptureAsync(correctionCategoryPath: Category, correctionDecision: OriginalRule);
        var pending = Assert.Single(await service.PendingCorrectionsAsync("devin", 10, true));
        var turn = pending.TurnId;
        var key = pending.CandidateId;
        Assert.Contains(turn.ToString(), captured);
        Assert.DoesNotContain(OriginalRule, captured);
        Assert.Equal(2, (await service.PendingCorrectionsAsync("devin", 100)).Count);
        foreach (var response in new[] { await owner.SearchAsync(lookupProbe), await owner.RecallAsync(lookupProbe), await owner.RecentAsync() })
        {
            Assert.Contains("llm_wiki_pending_corrections(durableOnly=true)", response);
            Assert.DoesNotContain(OriginalRule, response);
        }
        foreach (var response in new[] { await other.SearchAsync(lookupProbe), await other.RecallAsync(lookupProbe), await other.RecentAsync() })
            Assert.DoesNotContain("llm_wiki_pending_corrections", response);
        Assert.Equal(pending, Assert.Single(await service.PendingCorrectionsAsync("devin", 10, durableOnly: true)));
        Assert.Contains("MEMORY_OPEN_INTAKE_REQUIRES_TURN_ID", await owner.ValidateCaptureCompletionAsync(
            JsonSerializer.Serialize(legacyReport)));
        Assert.Contains(turn.ToString(),
            await owner.CaptureAsync(searchText, correctionCategoryPath: Category, correctionDecision: OriginalRule));
        Assert.Equal(2, (await service.GetMemoryActivityAsync("devin", 30, turn, DateTime.UnixEpoch)).Count);
        Assert.Empty(await service.GetMemoryActivityAsync("jane", 30, turn, DateTime.UnixEpoch));

        var activation = new LlmWikiActivationProfile("When exercising the synthetic fixture", "For actual memories", "Fixture only");
        var ambiguous = await Assert.ThrowsAsync<McpException>(() =>
            owner.CommitCorrectionAsync(turn, key, activationJson: Activation, activation: activation));
        Assert.Contains("CORRECTION_ACTIVATION_AMBIGUOUS", ambiguous.Message);
        var mergeWithoutTarget = await Assert.ThrowsAsync<McpException>(() =>
            owner.CommitCorrectionAsync(turn, key, retainedContent: OriginalRule, activation: activation));
        Assert.Contains("CORRECTION_EXISTING_TARGET_REQUIRED", mergeWithoutTarget.Message);
        Assert.DoesNotContain(OriginalRule, mergeWithoutTarget.Message);
        Assert.Equal(turn, Assert.Single(await service.PendingCorrectionsAsync("devin", 10, true)).TurnId);
        var committed = await owner.CommitCorrectionAsync(turn, key, activation: activation);
        using var saved = JsonDocument.Parse(committed);
        var id = saved.RootElement.GetProperty("entryId").GetGuid();
        Assert.True(saved.RootElement.GetProperty("turnComplete").GetBoolean());
        var savedVersion = saved.RootElement.GetProperty("version").GetDateTime();
        var review = new SessionCorrectionReview(id, savedVersion, "applied", "Applied to the synthetic fixture.");
        Assert.Contains("\"passed\":true", await owner.ValidateSessionCorrectionsAsync(JsonSerializer.Serialize(new[] { review })));
        Assert.Equal(committed, await owner.CommitCorrectionAsync(turn, key));
        Assert.Empty(await service.PendingCorrectionsAsync("devin", 10, true));
        Assert.Equal(legacy, Assert.Single(await service.PendingCorrectionsAsync("devin", 100)));
        Assert.DoesNotContain("llm_wiki_pending_corrections", await owner.RecallAsync(lookupProbe));
        Assert.Contains("\"passed\":true", await owner.ValidateCaptureCompletionAsync(
            JsonSerializer.Serialize(legacyReport with { TurnId = legacy.TurnId })));
        var entry = Assert.IsType<LlmWikiEntryResponse>(await service.GetEntryAsync("devin", id.ToString()));
        Assert.Equal(entry.UpdatedAt, savedVersion);
        Assert.Contains(OriginalRule, entry.Content);
        Assert.Contains(id.ToString(), await owner.SessionCorrectionsAsync(categoryPath: "tests/memory"));
        Assert.DoesNotContain(id.ToString(), await owner.SessionCorrectionsAsync(categoryPath: "tests/mem"));
        Assert.DoesNotContain(id.ToString(), await other.SessionCorrectionsAsync(categoryPath: "tests/memory"));
        Assert.Contains("SESSION_RULE_MISSING", await owner.ValidateSessionCorrectionsAsync("[]"));
        Assert.Contains("SESSION_RULE_STALE_OR_UNACCOUNTED", await owner.ValidateSessionCorrectionsAsync(
            JsonSerializer.Serialize(new[] { review with { Version = review.Version.AddSeconds(-1) } })));
        Assert.Contains("SESSION_RULE_UNKNOWN_FOR_OWNER", await other.ValidateSessionCorrectionsAsync(JsonSerializer.Serialize(new[] { review })));

        const string withdrawnRule = "This synthetic request was withdrawn before saving.";
        await owner.CaptureAsync(correctionCategoryPath: Category, correctionDecision: withdrawnRule);
        var retract = Assert.Single(await service.PendingCorrectionsAsync("devin", 10, true));
        var withdrawn = new SlogsMemoryCaptureCandidate(retract.CandidateId, "skip", false, false, false,
            CaptureChecked: true, Reason: "user-withdrawn") { DecisionText = withdrawnRule };
        var report = new SlogsMemoryCaptureCompletionReport([withdrawn]) { TurnId = retract.TurnId };
        var json = JsonSerializer.Serialize(report);
        Assert.Contains("CORRECTION_TURN_NOT_ASSESSED", await other.ValidateCaptureCompletionAsync(json));
        Assert.Contains("CORRECTION_WITHDRAWAL_REQUIRES_SINGLE_TRACKED_CANDIDATE",
            await owner.ValidateCaptureCompletionAsync(JsonSerializer.Serialize(report with { TurnId = null })));
        Assert.Contains("CORRECTION_CLASSIFICATION_REQUIRED", await owner.ValidateCaptureCompletionAsync(
            JsonSerializer.Serialize(report with { Candidates = [withdrawn with { Reason = "outside-authorized-scope" }] })));
        Assert.Equal(retract, Assert.Single(await service.PendingCorrectionsAsync("devin", 10, true)));
        Assert.Contains("\"passed\":true", await owner.ValidateCaptureCompletionAsync(json));
        Assert.Empty(await service.PendingCorrectionsAsync("devin", 10, true));
        var closed = Assert.Single(await service.GetCorrectionTurnAsync("devin", retract.TurnId));
        Assert.True(closed.Verified);
        Assert.Null(closed.EntryId);
        Assert.Null(closed.PendingDecision);
        Assert.Equal(savedVersion, (await service.GetEntryAsync("devin", id.ToString()))!.UpdatedAt);
        Assert.Contains("CORRECTION_WITHDRAWAL_MISMATCH", await owner.ValidateCaptureCompletionAsync(json));

        var nextKey = LlmWikiMcpTools.DecisionHash(RevisedRule);
        var nextTurn = await service.OpenMemoryIntakeAsync("devin", nextKey, Category, RevisedRule);
        Assert.Contains("requiresTargetChoice", await owner.CommitCorrectionAsync(nextTurn, nextKey));
        const string privateMarker = "synthetic-private-activation-mark";
        var invalidActivation = activation with { Scope = string.Concat(Enumerable.Repeat(privateMarker, 8)) };
        var malformedObject = await Assert.ThrowsAsync<McpException>(() =>
            owner.CommitCorrectionAsync(nextTurn, nextKey, id, entry.UpdatedAt, entry.Content, activation: invalidActivation));
        var malformedLegacyJson = await Assert.ThrowsAsync<McpException>(() =>
            owner.CommitCorrectionAsync(nextTurn, nextKey, id, entry.UpdatedAt, entry.Content, activationJson: "{\"scope\":\"" + privateMarker));
        foreach (var error in new[] { malformedObject, malformedLegacyJson })
        {
            Assert.Contains("CORRECTION_ACTIVATION_INVALID", error.Message);
            Assert.Contains("same turnId and candidateId", error.Message);
            Assert.DoesNotContain(privateMarker, error.Message);
        }
        Assert.Equal(entry.UpdatedAt, (await service.GetEntryAsync("devin", id.ToString()))?.UpdatedAt);
        Assert.Equal(nextTurn, Assert.Single(await service.PendingCorrectionsAsync("devin", 10, true)).TurnId);
        Assert.Contains("not_found", await other.DeleteMemoryAsync(id, entry.UpdatedAt));
        Assert.Contains("stale_version", await owner.DeleteMemoryAsync(id, entry.UpdatedAt.AddSeconds(-1)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            owner.CommitCorrectionAsync(nextTurn, nextKey, id, entry.UpdatedAt.AddSeconds(-1), entry.Content));
        Assert.Contains("pending_correction", await owner.DeleteMemoryAsync(id, entry.UpdatedAt));
        var merged = await owner.CommitCorrectionAsync(nextTurn, nextKey, id, entry.UpdatedAt, entry.Content, activationJson: Activation);
        using var mergedResult = JsonDocument.Parse(merged);
        var mergedVersion = mergedResult.RootElement.GetProperty("version").GetDateTime();
        Assert.NotEqual(savedVersion, mergedVersion);
        Assert.Contains("SESSION_RULE_STALE_OR_UNACCOUNTED", await owner.ValidateSessionCorrectionsAsync(JsonSerializer.Serialize(new[] { review })));
        Assert.Contains("\"passed\":true", await owner.ValidateSessionCorrectionsAsync(JsonSerializer.Serialize(new[] { review with { Version = mergedVersion } })));
        Assert.Equal(merged, await owner.CommitCorrectionAsync(turn, key));
        var updated = Assert.IsType<LlmWikiEntryResponse>(await service.GetEntryAsync("devin", id.ToString()));
        Assert.Equal(updated.UpdatedAt, mergedVersion);
        Assert.Contains(RevisedRule, updated.Content);
        Assert.Contains(OriginalRule, updated.Content);
        Assert.Equal(entry.SourcePrompt, updated.SourcePrompt);
        var reused = await service.UpdateAsync("devin", id.ToString(), new(updated.SourcePrompt, updated.Content, null, null, null),
            sourceAction: "merge", expectedVersion: updated.UpdatedAt);
        Assert.True(reused?.ReusedUnchanged);

        var events = await owner.MemoryActivityAsync(turnId: nextTurn);
        Assert.Contains("target_choice_required", events);
        Assert.Contains("stale_version", events);
        Assert.Contains("invalid_activation", events);
        Assert.Contains("verified", events);
        Assert.DoesNotContain(OriginalRule, events);
        Assert.DoesNotContain(RevisedRule, events);
        Assert.DoesNotContain(Category, events);
        const string replacementRule = "Use only the replacement synthetic decision for this fixture.";
        var replacementKey = LlmWikiMcpTools.DecisionHash(replacementRule);
        var replacementTurn = await service.OpenMemoryIntakeAsync("devin", replacementKey, Category, replacementRule);
        var replacementResult = await owner.CommitCorrectionAsync(replacementTurn, replacementKey, id, updated.UpdatedAt, retainedContent: "");
        Assert.Contains("\"turnComplete\":true", replacementResult);
        var replaced = Assert.IsType<LlmWikiEntryResponse>(await service.GetEntryAsync("devin", id.ToString()));
        Assert.Equal(replacementRule, replaced.Content);
        Assert.Equal(replacementRule, LlmWikiActivationProfile.DecisionText(replaced.SourcePrompt));
        Assert.Equal(updated.Activation, replaced.Activation);
        Assert.Equal(replacementRule, replaced.Title);
        Assert.Equal(updated.Slug, replaced.Slug);
        Assert.Equal(updated.CategoryPath, replaced.CategoryPath);
        Assert.Contains(replaced.Sources, source => source.Content == OriginalRule);
        Assert.Contains(replaced.Sources, source => source.Content?.Contains(RevisedRule, StringComparison.Ordinal) == true);
        var currentDocument = await owner.ReadAsync(id.ToString());
        Assert.DoesNotContain(OriginalRule, currentDocument);
        Assert.DoesNotContain(RevisedRule, currentDocument);
        Assert.Contains(OriginalRule, await owner.ReadAsync(id.ToString(), includeProvenance: true, provenanceLimit: 3));
        Assert.Null(await service.GetEntryAsync("jane", id.ToString()));
        var replacementEvents = await owner.MemoryActivityAsync(turnId: replacementTurn);
        Assert.Contains("verified", replacementEvents);
        Assert.DoesNotContain(replacementRule, replacementEvents);
        Assert.DoesNotContain(id.ToString(), await other.MemoryActivityAsync(turnId: replacementTurn));
        Assert.Equal(replacementResult, await owner.CommitCorrectionAsync(replacementTurn, replacementKey));
        var replayed = Assert.IsType<LlmWikiEntryResponse>(await service.GetEntryAsync("devin", id.ToString()));
        Assert.Equal(replaced.Sources.Count, replayed.Sources.Count);
        Assert.Equal(replaced.UpdatedAt, replayed.UpdatedAt);

        const string explicitRule = "Use the explicit synthetic decision for this fixture.";
        const string explicitPrompt = "Compare the formatting requirements for the synthetic fixture.";
        const string explicitTitle = "Synthetic test fixture";
        var explicitKey = LlmWikiMcpTools.DecisionHash(explicitRule);
        var explicitTurn = await service.OpenMemoryIntakeAsync("devin", explicitKey, Category, explicitRule);
        await owner.CommitCorrectionAsync(explicitTurn, explicitKey, id, replaced.UpdatedAt,
            retainedContent: "", mergedPrompt: explicitPrompt, title: explicitTitle);
        var explicitEntry = Assert.IsType<LlmWikiEntryResponse>(await service.GetEntryAsync("devin", id.ToString()));
        Assert.Equal(explicitRule, explicitEntry.Content);
        Assert.Equal(explicitPrompt, LlmWikiActivationProfile.DecisionText(explicitEntry.SourcePrompt));
        Assert.Equal(explicitTitle, explicitEntry.Title);

        const string finalRule = "Use the final synthetic decision for this fixture.";
        var finalKey = LlmWikiMcpTools.DecisionHash(finalRule);
        var finalTurn = await service.OpenMemoryIntakeAsync("devin", finalKey, Category, finalRule);
        await owner.CommitCorrectionAsync(finalTurn, finalKey, id, explicitEntry.UpdatedAt, retainedContent: "");
        var finalEntry = Assert.IsType<LlmWikiEntryResponse>(await service.GetEntryAsync("devin", id.ToString()));
        Assert.Equal(finalRule, LlmWikiActivationProfile.DecisionText(finalEntry.SourcePrompt));
        Assert.Equal(explicitTitle, finalEntry.Title);
        Assert.Equal("deleted", await service.DeleteMemoryAsync("devin", id, finalEntry.UpdatedAt));
        Assert.Null(await service.GetEntryAsync("devin", id.ToString()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.CommitCorrectionAsync(nextTurn, nextKey));
        Assert.DoesNotContain(id.ToString(), await other.MemoryActivityAsync());
        await using var db = await factory.CreateDbContextAsync();
        Assert.False(await db.LlmWikiEntrySources.AnyAsync(source => source.EntryId == id));
        Assert.False(await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "LlmWikiMcpAudits" WHERE "OwnerUserName"='devin'
                AND ("QueryPreview"={searchText} OR "QueryPreview"={OriginalRule} OR ("MemoryOutcome" IS NOT NULL AND "QueryPreview"<>''))) AS "Value"
            """).SingleAsync());
    }

    private static LlmWikiMcpTools Tools(string user, LlmWikiService service, SlogsMcpPolicyPromptService? policy = null) =>
        new(new TestHttpContextAccessor { HttpContext = new DefaultHttpContext
        {
            User = SlogsAuthentication.CreatePrincipal(new AuthUser { UserName = user, DisplayName = user })
        } }, service, policy!);

    private sealed class TestHttpContextAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    public sealed class MemoryDatabaseFactAttribute : FactAttribute
    {
        public MemoryDatabaseFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
                Skip = "Set SLOGS_MEMORY_ACTIVITY_TEST_DATABASE to the isolated local pgvector test database.";
        }
    }

    private sealed class TestEmbedding : IKnowledgeEmbeddingService
    {
        public string Model => "synthetic-test";
        public int Dimensions => 1024;
        public bool SupportsFullFunctionReranking => false;
        public Task<IReadOnlyList<float>> EmbedDocumentAsync(string document, CancellationToken cancellationToken)
        {
            var vector = new float[Dimensions];
            vector[0] = 1;
            return Task.FromResult<IReadOnlyList<float>>(vector);
        }
        public Task<IReadOnlyList<float>> EmbedQueryAsync(string query, CancellationToken cancellationToken) =>
            EmbedDocumentAsync(query, cancellationToken);
        public Task<IReadOnlyList<IReadOnlyList<float>>> EmbedDocumentsAsync(
            IReadOnlyList<string> documents, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeRerankScore>> ScorePairsAsync(
            string query, IReadOnlyList<string> passages, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
