using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class SlogsRecallApplicationTests
{
    [Theory]
    [InlineData("에이전틱 셰이핑 및 slogs llm wiki 정책 및 mcp를 미세하게 정비하고 잘 동작하도록 분석, 교정해줘.", true)]
    [InlineData("slogs llm wiki 정책 교정 이력을 조사해줘", false)]
    [InlineData("지난 발음 교정을 기억해줘", false)]
    [InlineData("이런일이 발생하지 않도록 에이전틱 셰이핑과 그것을 사용하는 슬로그도 개선해줘", true)]
    [InlineData("에이전틱 셰이핑과 슬로그의 워크플로우를 재발 방지하도록 개선해줘", true)]
    [InlineData("에이전틱 셰이핑이 좋네요. 슬로그 화면도 예쁘게 개선해줘", false)]
    [InlineData("에이전틱 셰이핑과 그것을 사용하는 슬로그도 좋아요", false)]
    [InlineData("슬로그에 이번 교정을 기억해줘", false)]
    public void Policy_maintenance_requires_explicit_asset_and_change_request(string request, bool expected)
        => Assert.Equal(expected, SlogsMcpPolicyPromptService.IsExplicitPromptUpdateRequest(request));

    private static JsonObject Plan()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Slogs.slnx"))) root = root.Parent!;
        return JsonNode.Parse(File.ReadAllText(Path.Combine(root.FullName,
            "tests/Fixtures/slogs-recall-application.v1.json")))!["cases"]![0]!["report"]!.DeepClone().AsObject();
    }

    [Fact]
    public void Missing_required_memory_is_rejected_even_when_another_fact_is_bound()
    {
        var plan = Plan();
        plan["requiredEntryIds"] = new JsonArray(Guid.NewGuid().ToString());
        Assert.Contains("RECALL_REQUIRED_ENTRY_MISSING", SlogsRecallApplicationContract.EvaluateJson(plan.ToJsonString()));
    }

    [Fact]
    public void Unrelated_contrary_evidence_does_not_authorize_reasking_known_fact()
    {
        var plan = Plan();
        plan["nextAction"]!["kind"] = "ask-user";
        plan["nextAction"]!["contraryEvidenceReference"] = "unrelated-new-log";
        plan["nextAction"]!["asksToReconfirmFactIds"] = new JsonArray("fish-source-feedback");
        Assert.Contains("RECALL_DUPLICATE_QUESTION", SlogsRecallApplicationContract.EvaluateJson(plan.ToJsonString()));
    }

    [Fact]
    public void Scoped_changed_evidence_allows_narrow_reconfirmation()
    {
        var plan = Plan();
        plan["nextAction"]!["kind"] = "ask-user";
        plan["nextAction"]!["contraryEvidenceReference"] = "current-input-diff";
        plan["nextAction"]!["reconfirmationReason"] = "input-dependencies-changed";
        plan["nextAction"]!["changedFactIds"] = new JsonArray("fish-source-feedback");
        plan["nextAction"]!["asksToReconfirmFactIds"] = new JsonArray("fish-source-feedback");
        Assert.Empty(SlogsRecallApplicationContract.EvaluateJson(plan.ToJsonString()));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("{\"schemaVersion\":true}")]
    public void Invalid_reports_are_rejected_without_unhandled_exceptions(string json)
        => Assert.Contains("RECALL_REPORT_INVALID", SlogsRecallApplicationContract.EvaluateJson(json));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Oversized_writes_fail_before_embedding_or_database_work(bool update)
    {
        var service = new LlmWikiService(null!, null!);
        var prompt = new string('p', 12_001);
        var error = update
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync("alice", "entry", new(prompt, null, null, null, null)))
            : await Assert.ThrowsAsync<InvalidOperationException>(() => service.RememberAsync("alice", new(prompt, null, null, null, null)));
        Assert.Contains("LLM_WIKI_PROMPT_TOO_LARGE", error.Message);
        var content = new string('c', 80_001);
        error = update
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync("alice", "entry", new("valid", content, null, null, null)))
            : await Assert.ThrowsAsync<InvalidOperationException>(() => service.RememberAsync("alice", new("valid", content, null, null, null)));
        Assert.Contains("LLM_WIKI_CONTENT_TOO_LARGE", error.Message);
    }

    [Fact]
    public void Compact_recall_exposes_tail_omission_and_required_full_read()
    {
        var entry = new LlmWikiEntryResponse(Guid.NewGuid(), "entry", "title", "summary",
            new string('x', 2500) + "LATEST-CORRECTION", "prompt", [], "project/test", 2,
            DateTime.UnixEpoch, DateTime.UnixEpoch, null, 0, false, null, []);
        var text = LlmWikiMcpTools.FormatRecallEntryMarkdown(entry, 80, 1, 1, "");
        Assert.Contains("fullReadRequired: true", text);
        Assert.Contains("llm_wiki_read", text);
        Assert.DoesNotContain("LATEST-CORRECTION", text);
        Assert.Contains("LATEST-CORRECTION", LlmWikiService.FormatEntryMarkdown(entry));
    }

    [Fact]
    public async Task Mcp_checks_actual_owner_version_and_statement_before_allowing_action()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var factory = new Factory(new DbContextOptionsBuilder<SlogsDbContext>().UseSqlite(connection).Options);
        var plan = Plan();
        var fact = plan["facts"]![0]!;
        var id = Guid.Parse(fact["entryId"]!.GetValue<string>());
        var updated = DateTime.Parse(fact["entryVersion"]!.GetValue<string>(), null,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
            db.Users.Add(new() { UserName = "alice", DisplayName = "Alice", Password = "unused" });
            db.LlmWikiEntries.Add(new() { Id = id, OwnerUserName = "alice", Slug = "feedback", Title = "Feedback",
                SourcePrompt = "Correction", Content = fact["statement"]!.GetValue<string>(), UpdatedAt = updated });
            await db.SaveChangesAsync();
        }
        var context = new DefaultHttpContext();
        var tools = new LlmWikiMcpTools(new HttpContextAccessor { HttpContext = context }, new(factory, null!), null!);
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.ValidateRecallApplicationAsync(plan.ToJsonString()));
        context.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice")], "test"));
        Assert.True(JsonDocument.Parse(await tools.ValidateRecallApplicationCoreAsync("alice", plan.ToJsonString())).RootElement.GetProperty("passed").GetBoolean());
        plan["event"] = "tool-denied";
        plan["requiredEntryIds"] = new JsonArray(id.ToString());
        Assert.Contains("RECOVERY_ASSESSMENT_REQUIRED", await tools.ValidateRecallApplicationCoreAsync("alice", plan.ToJsonString()));
        plan["toolRejection"] = new JsonObject
        {
            ["schemaVersion"] = 1, ["operation"] = "delete", ["denialEvidenceReference"] = "denied-delete",
            ["recallStatus"] = "read-confirmed", ["recallEvidenceReference"] = "current-read",
            ["readEntryIds"] = new JsonArray(id.ToString()), ["scopePreserved"] = true, ["protectedInputsPreserved"] = true,
            ["claimsDeleted"] = false, ["decision"] = "report-blocked", ["blockedReason"] = "delete denied",
            ["selectedAlternativeId"] = "quarantine",
            ["alternatives"] = new JsonArray(new JsonObject { ["id"] = "quarantine", ["kind"] = "quarantine", ["authorized"] = true,
                ["availability"] = "allowed", ["target"] = "artifacts/must_delete", ["evidenceReference"] = "current-authorization" })
        };
        Assert.Contains("RECOVERY_AVAILABLE_NOT_APPLIED", await tools.ValidateRecallApplicationCoreAsync("alice", plan.ToJsonString()));
        plan["toolRejection"]!["decision"] = "execute-alternative";
        Assert.True(JsonDocument.Parse(await tools.ValidateRecallApplicationCoreAsync("alice", plan.ToJsonString())).RootElement.GetProperty("passed").GetBoolean());
        plan["toolRejection"]!["readEntryIds"] = new JsonArray(Guid.NewGuid().ToString());
        Assert.Contains("RECOVERY_MEMORY_NOT_BOUND", await tools.ValidateRecallApplicationCoreAsync("alice", plan.ToJsonString()));
        plan.Remove("toolRejection"); plan.Remove("event");
        fact["entryVersion"] = "2020-01-01T00:00:00Z";
        Assert.Contains("RECALL_ENTRY_STALE", await tools.ValidateRecallApplicationCoreAsync("alice", plan.ToJsonString()));
        fact["entryVersion"] = updated.ToString("O");
        fact["statement"] = "invented approval";
        Assert.Contains("RECALL_STATEMENT_NOT_FOUND", await tools.ValidateRecallApplicationCoreAsync("alice", plan.ToJsonString()));
        context.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bob")], "test"));
        Assert.Contains("RECALL_ENTRY_NOT_FOUND", await tools.ValidateRecallApplicationCoreAsync("bob", plan.ToJsonString()));
    }

    [Fact]
    public async Task Sop_review_tool_requires_authentication_and_bounds_input_before_audit()
    {
        var context = new DefaultHttpContext();
        var tools = new LlmWikiMcpTools(new HttpContextAccessor { HttpContext = context }, null!, null!);
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.ValidateSopReviewAsync("{}"));
        context.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice")], "test"));
        await Assert.ThrowsAsync<ArgumentException>(() => tools.ValidateSopReviewAsync(new string('x', 250_001)));
    }

    private sealed class Factory(DbContextOptions<SlogsDbContext> options) : IDbContextFactory<SlogsDbContext>
    {
        public SlogsDbContext CreateDbContext() => new(options);
        public Task<SlogsDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
