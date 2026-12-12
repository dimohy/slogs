using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class LlmWikiReadBudgetTests
{
    private static LlmWikiEntryResponse Entry() => new(Guid.NewGuid(), "entry", "title", "summary",
        "complete current content", "complete current prompt", [], "project/test", 2,
        DateTime.UnixEpoch, DateTime.UnixEpoch, null, 0, true, DateTime.UnixEpoch,
        Enumerable.Range(0, 43).Select(i => new LlmWikiSourceResponse(Guid.NewGuid(), "merge",
            $"raw-prompt-{i:D2}", new string('x', 10000), "raw title", null, "project/test",
            DateTime.UnixEpoch.AddSeconds(i))).ToArray());

    [Fact] public void Current_source_and_content_are_complete()
    {
        var text = LlmWikiService.FormatEntryMarkdown(Entry());
        Assert.Contains("complete current prompt", text);
        Assert.Contains("complete current content", text);
    }

    [Fact] public void Forty_three_merges_are_excluded_by_default()
    {
        var text = LlmWikiService.FormatEntryMarkdown(Entry());
        Assert.DoesNotContain("raw-prompt-", text);
        Assert.Contains("43 stored records omitted", text);
        Assert.True(text.Length < 2000);
    }

    [Fact] public void First_explicit_page_is_bounded()
    {
        var text = LlmWikiService.FormatEntryMarkdown(Entry(), true);
        Assert.Contains("raw-prompt-00", text);
        Assert.DoesNotContain("raw-prompt-01", text);
    }

    [Fact] public void Next_explicit_page_is_complete()
    {
        var text = LlmWikiService.FormatEntryMarkdown(Entry(), true, 1, 2);
        Assert.DoesNotContain("raw-prompt-00", text);
        Assert.Contains("raw-prompt-01", text);
        Assert.Contains("raw-prompt-02", text);
        Assert.DoesNotContain("raw-prompt-03", text);
    }

    [Fact] public void Pagination_preserves_stored_history()
    {
        var entry = Entry(); var original = entry.Sources.ToArray();
        _ = LlmWikiService.FormatEntryMarkdown(entry, true, 20, 2);
        Assert.Equal(original, entry.Sources);
        Assert.Equal(43, entry.Sources.Count);
    }

    [Fact] public void Empty_page_is_explicit()
        => Assert.Contains("No records in this page", LlmWikiService.FormatEntryMarkdown(Entry(), true, 43));

    [Fact] public void Invalid_pagination_is_rejected()
    {
        var entry = Entry();
        Assert.Throws<ArgumentOutOfRangeException>(() => LlmWikiService.FormatEntryMarkdown(entry, true, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LlmWikiService.FormatEntryMarkdown(entry, true, 0, 51));
        Assert.Throws<ArgumentOutOfRangeException>(() => LlmWikiService.FormatEntryMarkdown(entry, false, 1));
    }

    [Fact] public void Public_read_excludes_private_provenance()
        => Assert.DoesNotContain("raw-prompt-", LlmWikiService.FormatPublicEntryMarkdown("owner", Entry()));
}
