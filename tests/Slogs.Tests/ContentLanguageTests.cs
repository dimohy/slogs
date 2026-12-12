using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class ContentLanguageTests
{
    [Fact]
    public void RegisteredOptionsContainOnlyTheOriginalAndActualTranslations()
    {
        Assert.Equal(["ko"], PostLanguages.Registered("ko", []));
        Assert.Equal(["en", "ja"], PostLanguages.Registered("en", ["ja", null, "ja", "de"]));
        Assert.Equal(["ko", "en", "ja", "zh-Hans"], PostLanguages.Registered("en", ["zh-Hans", "ko", "ja"]));
    }

    [Fact]
    public void ExplicitChoiceOverridesTheBrowserWithoutInventingNewOptions()
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.AcceptLanguage = "ko-KR";
        var language = new ContentLanguage(new HttpContextAccessor { HttpContext = http });

        Assert.Equal("ja", language.For("ja"));
        Assert.Equal("zh-Hans", language.For("zh-hans"));
        Assert.Equal("en", language.For("de"));
        Assert.Equal("ko", language.For(null));
    }

    [Fact]
    public void PostgreSqlCompiledPostModelIncludesTranslationsAndOldAddress()
    {
        using var db = new SlogsDbContext(new DbContextOptionsBuilder<SlogsDbContext>()
            .UseNpgsql("Host=127.0.0.1;Database=unused").Options);
        var post = db.Model.FindEntityType(typeof(PostRecord))!;

        Assert.NotNull(post.FindProperty(nameof(PostRecord.Language)));
        Assert.NotNull(post.FindProperty(nameof(PostRecord.PreviousSlug)));
        Assert.Equal(nameof(PostRecord.TranslationOfId),
            Assert.Single(post.FindNavigation(nameof(PostRecord.Translations))!.ForeignKey.Properties).Name);
    }

    [Theory]
    [InlineData("ko-KR,ko;q=0.9", "ko")]
    [InlineData("ja-JP,ja;q=0.9,en;q=0.6", "ja")]
    [InlineData("zh-CN,zh;q=0.9,en;q=0.6", "zh-Hans")]
    [InlineData("zh-Hans-SG", "zh-Hans")]
    [InlineData("zh-TW", "en")]
    [InlineData("zh-Hant-CN,en;q=0.4", "en")]
    [InlineData("zh-HK,ja;q=0.6", "ja")]
    [InlineData("en-GB,ko;q=0.8", "en")]
    [InlineData("en-US;q=0.6,JA-JP;q=0.9", "ja")]
    [InlineData("ko-KR,ja-JP", "ko")]
    [InlineData("de-DE,de;q=0.9", "en")]
    [InlineData("de-DE,ja;q=0.8", "ja")]
    [InlineData("ko;q=0,fr;q=0.9", "en")]
    [InlineData("*", "en")]
    [InlineData(null, "en")]
    public void SelectsBrowserPreferenceAndDefaultsToEnglish(string? header, string language)
    {
        var http = new DefaultHttpContext();
        if (header is not null) http.Request.Headers.AcceptLanguage = header;
        var accessor = new HttpContextAccessor { HttpContext = http };
        Assert.Equal(language, new ContentLanguage(accessor).Current);
    }

    [Theory]
    [InlineData("ko", "ko")]
    [InlineData("zh-Hans", "zh-Hans")]
    [InlineData("de", "ja")]
    public void SitePreferenceOverridesTheBrowserIfSupported(string preference, string expected)
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.AcceptLanguage = "ja-JP";
        http.Request.Headers.Cookie = $"{ContentLanguage.CookieName}={preference}";
        var language = new ContentLanguage(new HttpContextAccessor { HttpContext = http });

        Assert.Equal(expected, language.Current);
        Assert.Equal("en", language.For("en"));
    }

    [Theory]
    [InlineData(SlogsLearningGuide.CodexMemoryPath, "?lang=ko", "ko")]
    [InlineData(SlogsLearningGuide.ObsidianNotePath, "?lang=zh-Hans", "zh-Hans")]
    [InlineData(SlogsLearningGuide.AgentsMdPath, "?lang=de", "ja")]
    [InlineData(SlogsLearningGuide.AgentsMdPath, "?lang=en&lang=ko", "ja")]
    [InlineData("/start", "?lang=en", "ja")]
    [InlineData("/start/missing", "?lang=en", "ja")]
    public void ExplicitLearningGuideEditionOnlyChangesKnownGuidePages(string path, string query, string expected)
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        http.Request.QueryString = new QueryString(query);
        http.Request.Headers.AcceptLanguage = "ko-KR";
        http.Request.Headers.Cookie = $"{ContentLanguage.CookieName}=ja";

        Assert.Equal(expected, new ContentLanguage(new HttpContextAccessor { HttpContext = http }).Current);
    }

    [Theory]
    [InlineData("ko-KR", "최근 대화")]
    [InlineData("en-US", "Recent discussions")]
    [InlineData("zh-CN", "最新讨论")]
    [InlineData("ja-JP", "最近の話題")]
    [InlineData("fr-FR", "Recent discussions")]
    public void UserInterfaceUsesTheSelectedLocale(string language, string expected)
    {
        Assert.Equal(expected, new UiText(language)["최근 대화"]);
    }

    [Theory]
    [InlineData("ko-KR", "ko_KR", "마크다운으로 본문을 작성하세요.")]
    [InlineData("en-US", "en_US", "Write your post in Markdown.")]
    [InlineData("ja-JP", "ja_JP", "本文を Markdown で書いてください。")]
    [InlineData("zh-Hans", "zh_CN", "使用 Markdown 撰写正文。")]
    [InlineData("fr-FR", "en_US", "Write your post in Markdown.")]
    public void MarkdownEditorUsesTheSameLanguageForThePromptAndToolbar(string language, string locale, string placeholder)
    {
        var ui = new UiText(language);
        Assert.Equal(locale, ui.EditorLocale);
        Assert.Equal(placeholder, ui.MarkdownPlaceholder);
    }

    [Fact]
    public void TagHeadingCanBeginWithAHashSymbol()
    {
        Assert.Equal("Tag #slogs", new UiText("en").Format("#{0} 태그", "slogs"));
    }
}
