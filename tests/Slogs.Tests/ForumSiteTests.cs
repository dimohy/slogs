using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class ForumSiteTests
{
    [Theory]
    [InlineData("/@editor/how-to-build")]
    [InlineData("/@editor")]
    [InlineData("/@editor/followers")]
    [InlineData("/writer/editor")]
    [InlineData("/post/automation-notes")]
    [InlineData("/recommended")]
    [InlineData("/series/ai")]
    [InlineData("/me/bookmarks")]
    [InlineData("/space")]
    public void RecognizesLegacySpaceLinks(string path) => Assert.True(SlogsSite.IsLegacySpacePath(path));

    [Theory]
    [InlineData("/")]
    [InlineData("/forum")]
    [InlineData("/forum/b/ai-news")]
    [InlineData("/api/posts/latest")]
    [InlineData("/auth/login")]
    [InlineData("/llm-wiki")]
    [InlineData("/mcp")]
    [InlineData("/postings")]
    public void LeavesForumAndSharedRoutesInPlace(string path) => Assert.False(SlogsSite.IsLegacySpacePath(path));

    [Fact]
    public void OnlyNavigableMarkdownLinksAreCounted()
    {
        var page = new ContentLinkPage("post", Guid.NewGuid(), "en", null);
        const string markdown = """
            [Guide](/guide) [Japanese](https://example.org/日本語) <https://example.org/read>
            [Ref][doc] https://example.org/plain

            ![Image](/image.png) [Heading](#start) [Mail](mailto:reader@example.org)
            `[Code](https://example.org/inline)`

            [doc]: https://example.org/docs?a=1&b=2

            ```
            [Sample](https://example.org/code)
            ```
            """;

        Assert.Equal(
            ["https://space.slogs.dev/guide", "https://example.org/%E6%97%A5%E6%9C%AC%E8%AA%9E",
             "https://example.org/read", "https://example.org/docs?a=1&b=2", "https://example.org/plain"],
            MarkdownRenderer.LinkDestinations(markdown)
                .Select(href => ContentLinkClicks.Destination(page, href)).OfType<string>().ToArray());
    }

    [Fact]
    public void ForumReadingLanguageDoesNotSplitRelatedLinkCounts()
    {
        var page = new ContentLinkPage("topic", Guid.NewGuid(), "ja", null);
        const string log = "https://space.slogs.dev/@editor/guide";
        Assert.Equal(log, ContentLinkClicks.Destination(page, PostLanguages.Link(log, page.Language)));
        Assert.Equal("https://slogs.dev/forum", ContentLinkClicks.Destination(page, "/forum"));
        Assert.Equal("https://example.org/read?lang=ja", ContentLinkClicks.Destination(page, "https://example.org/read?lang=ja"));
        Assert.NotEqual(ContentLinkClicks.Destination(page, log + "?part=1"), ContentLinkClicks.Destination(page, log + "?part=2"));
    }

    [Fact]
    public void CrossSiteLinksKeepLiveServiceHomesAndAnEscapedPostPath()
    {
        var forum = new Uri(SlogsSite.ForumOrigin);
        var space = new Uri(SlogsSite.SpaceOrigin);
        var local = new Uri("http://localhost:5001");
        var postPath = SlogsSite.LogPath("writer", "기록 이름");

        Assert.Equal("/@writer/%EA%B8%B0%EB%A1%9D%20%EC%9D%B4%EB%A6%84", postPath);
        Assert.Equal(SlogsSite.SpaceOrigin + postPath, SlogsSite.SpaceLink(forum, postPath));
        Assert.Equal(SlogsSite.ForumOrigin + "/forum", SlogsSite.ForumLink(space, "/forum"));
        Assert.Equal(SlogsSite.SpaceOrigin + "/", SlogsSite.SpaceHome(forum));
        Assert.Equal("/space", SlogsSite.SpaceHome(local));
        Assert.Equal(SlogsSite.ForumOrigin + "/", SlogsSite.ForumHome(space));
    }

    [Theory]
    [InlineData("https://slogs.dev/", true)]
    [InlineData("https://slogs.dev/login?returnUrl=%2Fforum%2Finbox", true)]
    [InlineData("https://slogs.dev/forum/t/f6128b1e-73ef-417a-9ddf-de6256129047", true)]
    [InlineData("https://slogs.dev/me/settings", true)]
    [InlineData("https://space.slogs.dev/", false)]
    [InlineData("https://space.slogs.dev/login?returnUrl=%2Fwrite", false)]
    [InlineData("https://space.slogs.dev/@editor/how-to-build", false)]
    [InlineData("http://localhost:5001/forum/b/ai-news", true)]
    [InlineData("http://localhost:5001/space", false)]
    public void SelectsServiceMenuForEachHostAndPage(string location, bool expectedForum)
        => Assert.Equal(expectedForum, SlogsSite.IsForumView(new Uri(location)));

    [Theory]
    [InlineData("slogs.dev", "https://slogs.dev")]
    [InlineData("SPACE.SLOGS.DEV", "https://space.slogs.dev")]
    [InlineData("other.example", "https://slogs.dev")]
    public void SitemapOriginUsesTheCanonicalServiceHosts(string host, string expected)
        => Assert.Equal(expected, SlogsSite.SitemapOrigin(host));

    [Fact]
    public async Task ForumSitemapContainsPublicTopicsAndNoticesButExcludesHiddenTopics()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddDbContextFactory<ForumDbContext>(options => options.UseSqlite(connection));
        services.AddDbContextFactory<SlogsDbContext>(options => options.UseSqlite(connection));
        await using var provider = services.BuildServiceProvider();
        var forumFactory = provider.GetRequiredService<IDbContextFactory<ForumDbContext>>();
        var logFactory = provider.GetRequiredService<IDbContextFactory<SlogsDbContext>>();
        await using var db = await forumFactory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
        var notice = new ForumTopicRecord { Id = Guid.NewGuid(), Board = ForumBoards.Announcements, Pinned = true };
        var topic = new ForumTopicRecord { Id = Guid.NewGuid(), Board = ForumBoards.VibeCoding, Closed = true, Language = "ko" };
        var hidden = new ForumTopicRecord { Id = Guid.NewGuid(), Board = ForumBoards.VibeCoding, Hidden = true };
        db.Topics.AddRange(notice, topic, hidden);
        db.Topics.AddRange(new ForumTopicRecord { TranslationOfId = topic.Id, Language = "en" },
            new ForumTopicRecord { TranslationOfId = topic.Id, Language = "ja", Hidden = true });
        await db.SaveChangesAsync();

        var accessor = new HttpContextAccessor();
        var forum = new ForumService(forumFactory, logFactory, accessor, new ContentLanguage(accessor));
        var entries = await forum.GetPublicSitemapEntriesAsync(10, CancellationToken.None);

        Assert.Equal(4, entries.Length);
        Assert.Equal(2, await forum.CountPublicSitemapTopicsAsync(CancellationToken.None));
        Assert.Contains(entries, entry => entry.Path == ForumBoards.TopicPath(topic.Id) + "?lang=en");
        Assert.DoesNotContain(entries, entry => entry.Path.Contains("lang=ja"));
        Assert.Contains(entries, entry => entry.Path == ForumBoards.TopicPath(notice.Id));
        Assert.Contains(entries, entry => entry.Path == ForumBoards.TopicPath(topic.Id));
        Assert.DoesNotContain(entries, entry => entry.Path == ForumBoards.TopicPath(hidden.Id));
    }

    [Fact]
    public async Task CrawlerContentReturnsOnlyPublicParentsAndPublishedEditions()
    {
        await using var forumConnection = new SqliteConnection("DataSource=:memory:");
        await using var blogConnection = new SqliteConnection("DataSource=:memory:");
        await forumConnection.OpenAsync();
        await blogConnection.OpenAsync();
        var services = new ServiceCollection();
        services.AddDbContextFactory<ForumDbContext>(options => options.UseSqlite(forumConnection));
        services.AddDbContextFactory<SlogsDbContext>(options => options.UseSqlite(blogConnection));
        await using var provider = services.BuildServiceProvider();
        var forumFactory = provider.GetRequiredService<IDbContextFactory<ForumDbContext>>();
        var blogFactory = provider.GetRequiredService<IDbContextFactory<SlogsDbContext>>();
        await using var forum = await forumFactory.CreateDbContextAsync();
        await using var blog = await blogFactory.CreateDbContextAsync();
        await forum.Database.EnsureCreatedAsync();
        await blog.Database.EnsureCreatedAsync();

        var topic = new ForumTopicRecord { Id = Guid.NewGuid(), Language = "ko", Body = "포럼 원문" };
        var hidden = new ForumTopicRecord { Id = Guid.NewGuid(), Language = "ko", Hidden = true, Body = "hidden topic" };
        topic.Translations.AddRange([
            new ForumTopicRecord { Id = Guid.NewGuid(), Language = "ja", Body = "公開フォーラム" },
            new ForumTopicRecord { Id = Guid.NewGuid(), Language = "en", Hidden = true, Body = "hidden translation" }
        ]);
        hidden.Translations.Add(new ForumTopicRecord { Id = Guid.NewGuid(), Language = "ja", Body = "hidden parent edition" });
        forum.Topics.AddRange(topic, hidden);
        await forum.SaveChangesAsync();

        var log = new PostRecord { Slug = "published", PreviousSlug = "old-log", Author = "writer", Language = "ko", Body = "슬로그 원문" };
        var draft = new PostRecord { Slug = "draft", Author = "writer", Language = "ko", IsDraft = true, Body = "draft log" };
        log.Translations.AddRange([
            new PostRecord { Slug = "published-ja", Author = "writer", Language = "ja", Body = "公開ブログ" },
            new PostRecord { Slug = "published-en", Author = "writer", Language = "en", IsDraft = true, Body = "draft translation" }
        ]);
        draft.Translations.Add(new PostRecord { Slug = "draft-ja", Author = "writer", Language = "ja", Body = "draft parent edition" });
        blog.Posts.AddRange(log, draft);
        await blog.SaveChangesAsync();

        var crawler = new PublicCrawlerContent(blogFactory, forumFactory);
        var forumGroup = Assert.Single(await crawler.LatestAsync(true, 10, default));
        var blogGroup = Assert.Single(await crawler.LatestAsync(false, 10, default));
        Assert.Equal("公開フォーラム", Assert.Single(forumGroup.Translations).Body);
        Assert.Equal("公開ブログ", Assert.Single(blogGroup.Translations).Body);
        Assert.Null(await crawler.ForumMarkdownAsync(hidden.Id, "ja", default));
        Assert.Null(await crawler.ForumMarkdownAsync(topic.Id, "en", default));
        Assert.Null(await crawler.BlogMarkdownAsync("draft-ja", "writer", null, default));
        Assert.Null(await crawler.BlogMarkdownAsync("published", "writer", "en", default));
        Assert.Null(await crawler.BlogMarkdownAsync("published", "another-writer", "ja", default));
        Assert.Equal("公開ブログ", (await crawler.BlogMarkdownAsync("old-log", "writer", "ja", default))?.Body);
        Assert.Equal("/@writer/published.md?lang=ja", (await crawler.BlogMarkdownAsync("published-ja", "writer", null, default))?.MarkdownPath);
    }

    [Fact]
    public void OperationalNoticesAreNotMemberBoards()
    {
        Assert.Collection(ForumBoards.Public,
            board => Assert.Equal("내가 만든 앱·서비스", board.Title),
            board => Assert.Equal("바이브 코딩 질문·팁", board.Title),
            board => Assert.Equal("AI 활용 사례", board.Title),
            board => Assert.Equal("AI 소식", board.Title));
        Assert.Null(ForumBoards.Find(ForumBoards.Announcements));
    }

    [Fact]
    public void ForumEditsFollowAuthorshipAndPreserveNoticePrivileges()
    {
        var author = new AuthUser { UserName = "writer" };
        var operatorUser = new AuthUser { UserName = AuthUser.AdminAuthorityUserName };
        var operatorMode = new AuthUser
        {
            UserName = AuthUser.AdminUserName,
            IsAdminMode = true,
            AdminModeSourceUserName = AuthUser.AdminAuthorityUserName
        };

        Assert.True(ForumBoards.CanEditTopic(author, author.UserName, "showcase", hidden: false));
        Assert.False(ForumBoards.CanEditTopic(author, author.UserName, "showcase", hidden: true));
        Assert.False(ForumBoards.CanEditTopic(author, author.UserName, ForumBoards.Announcements, hidden: false));
        Assert.False(ForumBoards.CanEditTopic(operatorUser, author.UserName, "showcase", hidden: false));
        Assert.False(ForumBoards.CanEditTopic(operatorUser, operatorUser.UserName, ForumBoards.Announcements, hidden: false));
        Assert.False(ForumBoards.CanEditTopic(null, author.UserName, "showcase", hidden: false));
        Assert.True(ForumBoards.CanEditTopic(operatorMode, operatorUser.UserName, ForumBoards.Announcements, hidden: false));
    }

    [Fact]
    public void AdminAccessRequiresTheSwitchedAdministratorIdentity()
    {
        var member = new AuthUser { UserName = AuthUser.AdminAuthorityUserName };
        var directAdmin = new AuthUser { UserName = AuthUser.AdminUserName };
        var switchedAdmin = new AuthUser
        {
            UserName = AuthUser.AdminUserName,
            IsAdminMode = true,
            AdminModeSourceUserName = AuthUser.AdminAuthorityUserName
        };

        var signedInMember = Assert.IsType<AuthUser>(SlogsAuthentication.TryCreateUser(SlogsAuthentication.CreatePrincipal(member)));
        Assert.False(signedInMember.IsAdmin);
        Assert.True(signedInMember.CanSwitchToAdminMode);
        Assert.Null(SlogsAuthentication.TryCreateUser(SlogsAuthentication.CreatePrincipal(directAdmin)));

        var signedInAdmin = Assert.IsType<AuthUser>(SlogsAuthentication.TryCreateUser(SlogsAuthentication.CreatePrincipal(switchedAdmin)));
        Assert.True(signedInAdmin.IsAdmin);
        Assert.True(signedInAdmin.CanExitAdminMode);
    }
}
