using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class LlmWikiMemorySelectionTests
{
    private static readonly LlmWikiActivationProfile Profile = new(
        "Slogs 서비스의 한국어 UI 문구를 작성하거나 수정할 때",
        "사용자 글의 인용문이나 다른 서비스의 브랜드 문구에는 일괄 적용하지 않음",
        "Slogs UI와 서비스 소개");

    private static LlmWikiEntryResponse Entry(string prompt, string content = "procedure-body-unique") => new(
        Guid.NewGuid(), "copy", "Slogs 문구", "선택용 요약", content, prompt, [], "slogs/ui/copy", 3,
        DateTime.UnixEpoch, DateTime.UnixEpoch, null, 0, false, null, []);

    [Fact]
    public void Activation_roundtrips_without_rewriting_the_current_decision()
    {
        var prompt = LlmWikiActivationProfile.Apply("현재 결정과 범위", Profile);
        Assert.Equal(Profile, LlmWikiActivationProfile.Read(prompt));
        Assert.EndsWith("현재 결정과 범위", prompt);
        Assert.Equal("현재 결정과 범위", LlmWikiActivationProfile.DecisionText(prompt));
        Assert.Equal(prompt, LlmWikiActivationProfile.Apply(prompt, null));
        Assert.Equal(prompt, LlmWikiActivationProfile.Apply("현재 결정과 범위", null, prompt));
    }

    [Fact]
    public void Explicit_update_replaces_conditions_without_duplicate_headers()
    {
        var original = LlmWikiActivationProfile.Apply("decision", Profile);
        var changed = Profile with { Scope = "Slogs 로그인 화면" };
        var updated = LlmWikiActivationProfile.Apply(original, changed);
        Assert.Equal(changed, LlmWikiActivationProfile.Read(updated));
        Assert.Equal(1, updated.Split(LlmWikiActivationProfile.Start).Length - 1);
        Assert.EndsWith("decision", updated);
    }

    [Fact]
    public void Profiled_recall_returns_selection_metadata_and_requires_read_without_loading_procedure()
    {
        var entry = Entry(LlmWikiActivationProfile.Apply("source-prompt-unique", Profile));
        var text = LlmWikiMcpTools.FormatRecallEntryMarkdown(entry, 96, 1, 15, "");
        Assert.Contains(Profile.UseWhen, text);
        Assert.Contains(Profile.AvoidWhen, text);
        Assert.Contains(Profile.Scope, text);
        Assert.Contains("fullReadRequired: true", text);
        Assert.Contains("llm_wiki_read", text);
        Assert.DoesNotContain("procedure-body-unique", text);
        Assert.DoesNotContain("source-prompt-unique", text);
        Assert.Contains("procedure-body-unique", LlmWikiService.FormatEntryMarkdown(entry));
    }

    [Fact]
    public void Legacy_memory_is_explicitly_unprofiled_without_invented_conditions()
    {
        Assert.Null(LlmWikiActivationProfile.Read("ordinary fact"));
        var text = LlmWikiMcpTools.FormatRecallEntryMarkdown(Entry("ordinary fact"), 96, 1, 15, "");
        Assert.Contains("unprofiled", text);
        Assert.DoesNotContain("useWhen:", text);
        Assert.Contains("fullReadRequired: true", text);
        Assert.DoesNotContain("procedure-body-unique", text);
    }

    [Fact]
    public void Public_recall_requires_the_public_owner_scoped_read_tool()
    {
        var text = LlmWikiMcpTools.FormatRecallEntryMarkdown(Entry("fact"), 96, 1, 15, "", "llm_wiki_public_read", "alice");
        Assert.Contains("Call llm_wiki_public_read", text);
        Assert.Contains("ownerUserName=alice", text);
        Assert.DoesNotContain("Call llm_wiki_read ", text);
    }

    [Fact]
    public async Task Malformed_or_oversized_selection_fails_before_db_or_embedding()
    {
        var service = new LlmWikiService(null!, null!);
        foreach (var profile in new[] { Profile with { UseWhen = "" }, Profile with { AvoidWhen = "line\nbreak" }, Profile with { Scope = "line\u2028break" }, Profile with { Scope = new string('x', 121) } })
            await Assert.ThrowsAsync<ArgumentException>(() => service.RememberAsync("alice", new("decision", "content", "title", null, Activation: profile)));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RememberAsync("alice", new(LlmWikiActivationProfile.Start + "\nbroken", "content", "title", null)));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RememberAsync("alice", new(new string('x', 11_999), "content", "title", null, Activation: Profile)));
        Assert.Contains("LLM_WIKI_PROMPT_TOO_LARGE", error.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RememberAsync("alice", new("", "content", "title", null, Activation: Profile)));
    }

    [Fact]
    public async Task Stored_profile_reaches_search_and_read_and_preserves_private_owner_boundary()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var factory = new Factory(new DbContextOptionsBuilder<SlogsDbContext>().UseSqlite(connection).Options);
        var id = Guid.NewGuid();
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Users.Add(new() { UserName = "alice", DisplayName = "Alice", Password = "test" });
            db.LlmWikiEntries.Add(new() { Id = id, OwnerUserName = "alice", Slug = "copy", Title = "copy", SourcePrompt = LlmWikiActivationProfile.Apply("decision", Profile), Content = "procedure-body-unique", CategoryPath = "slogs/ui/copy" });
            await db.SaveChangesAsync();
        }
        var service = new LlmWikiService(factory, null!);
        var results = await service.SearchAsync("alice", null, categoryPath: "slogs/ui");
        Assert.Equal(Profile, Assert.Single(results).Activation);
        var selection = LlmWikiService.FormatSearchResultsMarkdown(results);
        Assert.Contains(Profile.AvoidWhen, selection);
        Assert.Contains("Scores", selection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("procedure-body-unique", selection);
        var entry = await service.GetEntryAsync("alice", id.ToString());
        Assert.Equal(Profile, entry!.Activation);
        Assert.False(entry.IsPublic);
        Assert.Null(await service.GetPublicEntryAsync("alice", id.ToString()));
        Assert.Null(await service.GetEntryAsync("bob", id.ToString()));
        Assert.Empty(await service.SearchAsync("bob", null));
        Assert.Null(await service.UpdateAsync("bob", id.ToString(), new("changed", null, null, null)));
    }

    [Fact]
    public void Both_policy_languages_keep_selection_storage_and_application_separate()
    {
        Assert.Contains("MS-SELECT-001", SlogsMcpPolicyPrompt.BuildKoreanMarkdown());
        Assert.Contains("MS-SELECT-001", SlogsMcpPolicyPrompt.BuildEnglishMarkdown());
        Assert.Contains("unprofiled", SlogsMemorySelectionPolicy.KoreanMarkdown);
        Assert.Contains("permissions", SlogsMemorySelectionPolicy.EnglishMarkdown);
    }

    private sealed class Factory(DbContextOptions<SlogsDbContext> options) : IDbContextFactory<SlogsDbContext>
    {
        public SlogsDbContext CreateDbContext() => new(options);
        public Task<SlogsDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
