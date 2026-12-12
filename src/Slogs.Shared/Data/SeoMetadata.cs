using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text;
using System.Xml.Linq;

namespace Slogs.Data;

public sealed record SitemapEntry(string Path, DateTime? LastModified = null, string ChangeFrequency = "weekly", decimal Priority = 0.5m,
    IReadOnlyList<LanguageAlternate>? Alternates = null);

public sealed record LanguageAlternate(string Language, string Path)
{
    public static LanguageAlternate[] ForPublicEditions(string path, IReadOnlyList<string>? languages)
        => languages is { Count: > 1 }
            ? [.. languages.Select(language => new LanguageAlternate(language, PostLanguages.Link(path, language))), new("x-default", path)]
            : [];

    public static string CanonicalPath(string path, IReadOnlyList<string>? languages, string? requested, string? selected)
        => languages is { Count: > 1 } && PostLanguages.ManualChoice(requested) is not null && languages.Contains(selected)
            ? PostLanguages.Link(path, selected)
            : path;
}

public static class SeoMetadata
{
    public const string SiteName = "slogs";
    public const string SiteIconPath = "/favicon.svg";
    public const string DefaultDescription = "slogs는 Markdown으로 글을 쓰고, AI 작업에 필요한 결정과 선호를 LLM Wiki에 보관하는 블로그 서비스입니다.";
    public const string PublicFeedTitle = "slogs public knowledge-log feed";
    public const string PublicFeedDescription = "slogs에서 공개된 글이 최신순과 인기순으로 살펴볼 수 있는 목록입니다.";
    public const string ForumFeedTitle = "Slogs Forum";
    public const string ForumFeedDescription = "Public discussions and announcements from the Slogs Forum.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public static string AbsoluteUrl(string baseUri, string? pathOrUrl)
        => CreateAbsoluteUri(baseUri, pathOrUrl).ToString();

    public static string EscapedAbsoluteUrl(string baseUri, string? pathOrUrl)
        => CreateAbsoluteUri(baseUri, pathOrUrl).AbsoluteUri;

    private static Uri CreateAbsoluteUri(string baseUri, string? pathOrUrl)
    {
        if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var absolute)
            && IsHttpUrl(absolute))
        {
            return absolute;
        }

        var baseAddress = new Uri(EnsureTrailingSlash(baseUri), UriKind.Absolute);
        var relative = string.IsNullOrWhiteSpace(pathOrUrl)
            ? string.Empty
            : pathOrUrl.TrimStart('/');
        return new Uri(baseAddress, relative);
    }

    private static bool IsHttpUrl(Uri uri)
        => string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    public static string BuildRobotsTxt(string baseUri)
    {
        var sitemapUrl = EscapedAbsoluteUrl(baseUri, "/sitemap.xml");
        var llmsUrl = EscapedAbsoluteUrl(baseUri, "/llms.txt");
        var llmsFullUrl = EscapedAbsoluteUrl(baseUri, "/llms-full.txt");
        var rssUrl = EscapedAbsoluteUrl(baseUri, "/feed.xml");
        var atomUrl = EscapedAbsoluteUrl(baseUri, "/atom.xml");
        var jsonFeedUrl = EscapedAbsoluteUrl(baseUri, "/feed.json");
        return string.Join('\n', [
            "User-agent: *",
            "Allow: /",
            "Disallow: /me",
            // The old guide URL only redirects. The private wiki search remains blocked.
            "Allow: /me/llm-wiki$",
            // A bare /write rule also matches the public /writer directory.
            "Disallow: /write$",
            "Disallow: /write?",
            "Disallow: /write/",
            "Disallow: /edit",
            "Disallow: /login",
            "Disallow: /register",
            $"Sitemap: {sitemapUrl}",
            $"# LLM guide: {llmsUrl}",
            $"# Full knowledge-log Markdown: {llmsFullUrl}",
            $"# RSS knowledge-log feed: {rssUrl}",
            $"# Atom knowledge-log feed: {atomUrl}",
            $"# JSON knowledge-log feed: {jsonFeedUrl}",
            string.Empty
        ]);
    }

    public static string BuildSitemapXml(string baseUri, IEnumerable<SitemapEntry> entries)
    {
        XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
        XNamespace xhtml = "http://www.w3.org/1999/xhtml";
        var uniqueEntries = entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Path))
            .GroupBy(entry => EscapedAbsoluteUrl(baseUri, entry.Path), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(entry => entry.Priority).First())
            .OrderByDescending(entry => entry.Priority)
            .ThenBy(entry => entry.Path, StringComparer.Ordinal);

        var document = new XDocument(
            new XElement(ns + "urlset",
                new XAttribute(XNamespace.Xmlns + "xhtml", xhtml),
                uniqueEntries.Select(entry =>
                    new XElement(ns + "url",
                        new XElement(ns + "loc", EscapedAbsoluteUrl(baseUri, entry.Path)),
                        entry.Alternates?.Select(link => new XElement(xhtml + "link", new XAttribute("rel", "alternate"),
                            new XAttribute("hreflang", link.Language), new XAttribute("href", EscapedAbsoluteUrl(baseUri, link.Path)))),
                        entry.LastModified is null
                            ? null
                            : new XElement(ns + "lastmod", FormatDate(entry.LastModified.Value)),
                        new XElement(ns + "changefreq", entry.ChangeFrequency),
                        new XElement(ns + "priority", entry.Priority.ToString("0.0", CultureInfo.InvariantCulture))))));

        return document.ToString(SaveOptions.DisableFormatting);
    }

    public static IEnumerable<SitemapEntry> PublicEditionEntries(SitemapEntry entry, IReadOnlyList<string> languages)
    {
        var alternates = LanguageAlternate.ForPublicEditions(entry.Path, languages);
        return alternates.Length == 0 ? [entry] : alternates.Select(link =>
            entry with { Path = link.Path, Alternates = alternates, LastModified = null });
    }

    public static string BuildSitemapIndex(string baseUri, int pages)
    {
        XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";
        return new XElement(ns + "sitemapindex", Enumerable.Range(1, pages).Select(page =>
            new XElement(ns + "sitemap", new XElement(ns + "loc", EscapedAbsoluteUrl(baseUri, $"/sitemap.xml?page={page}")))))
            .ToString(SaveOptions.DisableFormatting);
    }

    public static string WebSiteJsonLd(string baseUri)
    {
        return SerializeJsonLd(new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "WebSite",
            ["name"] = SiteName,
            ["url"] = EscapedAbsoluteUrl(baseUri, "/"),
            ["description"] = DefaultDescription,
            ["image"] = EscapedAbsoluteUrl(baseUri, SiteIconPath),
            ["inLanguage"] = "ko-KR",
            ["potentialAction"] = new Dictionary<string, object?>
            {
                ["@type"] = "SearchAction",
                ["name"] = "Search slogs",
                ["description"] = "Search public knowledge logs by keyword, tag, or topic.",
                ["target"] = AbsoluteUrl(baseUri, "/?q={search_term_string}"),
                ["queryInput"] = "required name=search_term_string"
            }
        });
    }

    public static string CollectionPageJsonLd(string baseUri, string path, string name, string description)
    {
        return SerializeJsonLd(new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "CollectionPage",
            ["name"] = name,
            ["url"] = EscapedAbsoluteUrl(baseUri, path),
            ["description"] = description,
            ["inLanguage"] = "ko-KR",
            ["isPartOf"] = new Dictionary<string, object?>
            {
                ["@type"] = "WebSite",
                ["name"] = SiteName,
                ["url"] = EscapedAbsoluteUrl(baseUri, "/")
            }
        });
    }

    public static string PublicLogCollectionJsonLd(
        string baseUri,
        string path,
        string name,
        string description,
        IEnumerable<BlogPost> posts,
        int limit = 24)
    {
        var pageUrl = EscapedAbsoluteUrl(baseUri, path);
        var listId = $"{pageUrl}#public-log-flow";
        var publicPosts = posts
            .Where(post => !post.IsDraft)
            .Take(Math.Max(1, limit))
            .ToList();

        return SerializeJsonLd(new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@graph"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["@type"] = "CollectionPage",
                    ["@id"] = $"{pageUrl}#webpage",
                    ["name"] = name,
                    ["url"] = pageUrl,
                    ["description"] = description,
                    ["inLanguage"] = "ko-KR",
                    ["isPartOf"] = SiteReference(baseUri),
                    ["mainEntity"] = new Dictionary<string, object?>
                    {
                        ["@id"] = listId
                    }
                },
                new Dictionary<string, object?>
                {
                    ["@type"] = "ItemList",
                    ["@id"] = listId,
                    ["name"] = $"{name} 공개 글",
                    ["description"] = description,
                    ["itemListOrder"] = "https://schema.org/ItemListOrderDescending",
                    ["numberOfItems"] = publicPosts.Count,
                    ["itemListElement"] = publicPosts
                        .Select((post, index) => PublicLogListItem(baseUri, post, index + 1))
                        .ToList()
                }
            }
        });
    }

    public const int SloggerPostLimit = 12;

    public static string SloggerHomeJsonLd(
        string baseUri,
        string path,
        string displayName,
        string description,
        string? imageUrl,
        string userName,
        IEnumerable<BlogPost> posts,
        int limit = SloggerPostLimit)
    {
        var pageUrl = EscapedAbsoluteUrl(baseUri, path);
        var pageId = $"{pageUrl}#slogger-home";
        var personId = $"{pageUrl}#slogger";
        var publicLogFlowId = $"{pageUrl}#public-log-flow";
        var publicPosts = posts
            .Where(post => !post.IsDraft)
            .OrderByDescending(post => post.PublishedAt)
            .ThenBy(post => post.Title, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, limit))
            .ToList();

        return SerializeJsonLd(new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@graph"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["@type"] = "ProfilePage",
                    ["@id"] = pageId,
                    ["name"] = $"{displayName} 블로그 홈",
                    ["url"] = pageUrl,
                    ["description"] = description,
                    ["inLanguage"] = "ko-KR",
                    ["isPartOf"] = SiteReference(baseUri),
                    ["mainEntity"] = new Dictionary<string, object?>
                    {
                        ["@id"] = personId
                    },
                    ["hasPart"] = new Dictionary<string, object?>
                    {
                        ["@id"] = publicLogFlowId
                    }
                },
                new Dictionary<string, object?>
                {
                    ["@type"] = "Person",
                    ["@id"] = personId,
                    ["name"] = displayName,
                    ["alternateName"] = $"@{userName.TrimStart('@')}",
                    ["url"] = pageUrl,
                    ["image"] = string.IsNullOrWhiteSpace(imageUrl) ? null : EscapedAbsoluteUrl(baseUri, imageUrl),
                    ["description"] = description,
                    ["subjectOf"] = new Dictionary<string, object?>
                    {
                        ["@id"] = publicLogFlowId
                    }
                },
                new Dictionary<string, object?>
                {
                    ["@type"] = "ItemList",
                    ["@id"] = publicLogFlowId,
                    ["name"] = $"{displayName} 공개 글",
                    ["description"] = description,
                    ["itemListOrder"] = "https://schema.org/ItemListOrderDescending",
                    ["numberOfItems"] = publicPosts.Count,
                    ["itemListElement"] = publicPosts
                        .Select((post, index) => PublicLogListItem(baseUri, post, index + 1))
                        .ToList()
                }
            }
        });
    }

    public static string PublicLogNodeJsonLd(string baseUri, BlogPost post, string path, string? imageUrl)
    {
        return SerializeJsonLd(new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "CreativeWork",
            ["name"] = post.Title,
            ["headline"] = post.Title,
            ["description"] = post.Summary,
            ["url"] = EscapedAbsoluteUrl(baseUri, path),
            ["image"] = string.IsNullOrWhiteSpace(imageUrl) ? null : EscapedAbsoluteUrl(baseUri, imageUrl),
            ["author"] = new Dictionary<string, object?>
            {
                ["@type"] = "Person",
                ["name"] = post.Author,
                ["url"] = EscapedAbsoluteUrl(baseUri, WriterPath(post.Author))
            },
            ["publisher"] = new Dictionary<string, object?>
            {
                ["@type"] = "Organization",
                ["name"] = SiteName,
                ["url"] = EscapedAbsoluteUrl(baseUri, "/"),
                ["logo"] = new Dictionary<string, object?>
                {
                    ["@type"] = "ImageObject",
                    ["url"] = EscapedAbsoluteUrl(baseUri, SiteIconPath)
                }
            },
            ["datePublished"] = FormatDateTime(post.PublishedAt),
            ["dateModified"] = FormatDateTime(post.UpdatedAt),
            ["genre"] = "knowledge log",
            ["about"] = PublicLogTopics(baseUri, post),
            ["interactionStatistic"] = PublicLogInteractionStatistics(post),
            ["isPartOf"] = SiteReference(baseUri),
            ["keywords"] = post.Tags,
            ["inLanguage"] = post.Language ?? PostLanguages.Korean,
            ["mainEntityOfPage"] = new Dictionary<string, object?>
            {
                ["@type"] = "WebPage",
                ["@id"] = EscapedAbsoluteUrl(baseUri, path)
            }
        });
    }

    public static string WriterPath(string author)
        => $"/@{Uri.EscapeDataString(author)}";

    public static string PostPath(BlogPost post)
        => $"{WriterPath(post.Author)}/{Uri.EscapeDataString(post.Slug)}";

    public static string BuildLlmsTxt(
        string baseUri,
        IEnumerable<PublicReadingGroup> groups,
        IEnumerable<(string Tag, int Count)>? tags = null,
        IEnumerable<(string Series, int Count)>? series = null,
        IEnumerable<(string Author, int Count)>? authors = null)
    {
        var forum = IsForumOrigin(baseUri);
        var publicPosts = groups.SelectMany(group => group.Editions);
        var tagList = (tags ?? []).OrderByDescending(tag => tag.Count).ThenBy(tag => tag.Tag, StringComparer.OrdinalIgnoreCase).Take(40);
        var seriesList = (series ?? []).OrderByDescending(item => item.Count).ThenBy(item => item.Series, StringComparer.OrdinalIgnoreCase).Take(40);
        var authorList = (authors ?? []).OrderByDescending(author => author.Count).ThenBy(author => author.Author, StringComparer.OrdinalIgnoreCase).Take(40);

        var builder = new StringBuilder();
        builder.AppendLine(forum ? "# Slogs Forum" : "# slogs");
        builder.AppendLine();
        builder.AppendLine(forum
            ? "> Public discussions and announcements about AI, software and projects."
            : "> slogs is a knowledge-log platform for public Markdown logs, Slogger pages, tags, series, Slogs MCP, and LLM Wiki workflows.");
        builder.AppendLine();
        builder.AppendLine("Published editions may be available in Korean (ko), English (en), Simplified Chinese (zh-Hans), and Japanese (ja).");
        builder.AppendLine($"Canonical site: {EscapedAbsoluteUrl(baseUri, "/")}");
        if (!forum)
        {
            builder.AppendLine("Only public shared knowledge logs are exposed here. Private LLM Wiki memories, pre-publish logs, editor routes, and account pages are intentionally excluded.");
        }
        builder.AppendLine();
        builder.AppendLine(forum ? "## AI-readable forum topics" : "## AI-readable knowledge logs");
        builder.AppendLine();
        AppendMarkdownLink(builder, forum ? "Full public forum Markdown" : "Full public knowledge-log Markdown",
            EscapedAbsoluteUrl(baseUri, "/llms-full.txt"), forum ? "Public forum topics in Markdown." : "Single Markdown file containing the current public knowledge-log corpus.");
        AppendMarkdownLink(builder, "Sitemap", EscapedAbsoluteUrl(baseUri, "/sitemap.xml"), "Complete public URL set for conventional crawlers.");
        AppendMarkdownLink(builder, "Robots", EscapedAbsoluteUrl(baseUri, "/robots.txt"), "Crawler access guidance.");
        AppendMarkdownLink(builder, forum ? "RSS forum feed" : "RSS knowledge-log feed", EscapedAbsoluteUrl(baseUri, "/feed.xml"), forum ? "Public topics in RSS format." : "Public logs in RSS format.");
        AppendMarkdownLink(builder, forum ? "Atom forum feed" : "Atom knowledge-log feed", EscapedAbsoluteUrl(baseUri, "/atom.xml"), "Public items in Atom format.");
        AppendMarkdownLink(builder, forum ? "JSON forum feed" : "JSON knowledge-log feed", EscapedAbsoluteUrl(baseUri, "/feed.json"), "Public items in JSON Feed format.");
        builder.AppendLine();
        builder.AppendLine("## Core pages");
        builder.AppendLine();
        if (forum)
        {
            AppendMarkdownLink(builder, "Slogs Forum", EscapedAbsoluteUrl(baseUri, "/"), "Public discussion index.");
            AppendMarkdownLink(builder, "Getting started", EscapedAbsoluteUrl(baseUri, "/start"), "Hands-on guides for Slogs.");
            AppendMarkdownLink(builder, "Slogs LLM Wiki", EscapedAbsoluteUrl(baseUri, "/llm-wiki"), "Public introduction to the LLM Wiki.");
            AppendMarkdownLink(builder, "Slogs MCP prompt", EscapedAbsoluteUrl(baseUri, "/prompts/slogs-mcp.md"), "Connection and usage guidance.");
            AppendMarkdownLink(builder, "Blog Markdown index", EscapedAbsoluteUrl(SlogsSite.SpaceOrigin, "/llms.txt"), "Public Slogs knowledge logs.");
        }
        else
        {
            AppendMarkdownLink(builder, "Knowledge-log home", EscapedAbsoluteUrl(baseUri, "/"), "Public knowledge-log list and search navigation.");
            AppendMarkdownLink(builder, "Public log list", EscapedAbsoluteUrl(baseUri, "/post"), "Public knowledge logs by page.");
            AppendMarkdownLink(builder, "Tags", EscapedAbsoluteUrl(baseUri, "/tag"), "Public tag pages.");
            AppendMarkdownLink(builder, "Log series", EscapedAbsoluteUrl(baseUri, "/series"), "Public log series pages.");
            AppendMarkdownLink(builder, "Sloggers", EscapedAbsoluteUrl(baseUri, "/writer"), "Public Slogger pages.");
            AppendMarkdownLink(builder, "Forum Markdown index", EscapedAbsoluteUrl(SlogsSite.ForumOrigin, "/llms.txt"), "Public Slogs discussions.");
        }

        AppendTopicSection(builder, forum ? "Public forum topics" : "Public knowledge logs",
            publicPosts.Select(post => ($"{post.Title} [{post.Language}]", EscapedAbsoluteUrl(baseUri, post.MarkdownPath),
                $"{(forum ? "Public topic" : "Public log")} from @{post.Author}. {NormalizePlainText(post.Summary, 250)}")));
        AppendTopicSection(builder, "Tags", tagList.Select(tag => (tag.Tag, EscapedAbsoluteUrl(baseUri, $"/tag/{Uri.EscapeDataString(tag.Tag)}"), $"{tag.Count} public knowledge logs.")));
        AppendTopicSection(builder, "Log series", seriesList.Select(item => (item.Series, EscapedAbsoluteUrl(baseUri, $"/series/{Uri.EscapeDataString(item.Series)}"), $"{item.Count} public knowledge logs.")));
        AppendTopicSection(builder, "Sloggers", authorList.Select(author => ($"@{author.Author}", EscapedAbsoluteUrl(baseUri, WriterPath(author.Author)), $"{author.Count} public logs from this Slogger.")));

        return builder.ToString();
    }

    public static string BuildLlmsFullTxt(string baseUri, IEnumerable<PublicReadingGroup> groups)
    {
        var forum = IsForumOrigin(baseUri);
        var builder = new StringBuilder();
        builder.AppendLine(forum ? "# Slogs public forum Markdown" : "# slogs public knowledge-log Markdown");
        builder.AppendLine();
        builder.AppendLine(forum ? "> Current public Markdown corpus for the Slogs Forum." : "> Current public Markdown corpus for slogs.");
        builder.AppendLine();
        builder.AppendLine($"Canonical site: {EscapedAbsoluteUrl(baseUri, "/")}");
        builder.AppendLine($"Source index: {EscapedAbsoluteUrl(baseUri, "/llms.txt")}");
        builder.AppendLine();

        foreach (var post in groups.SelectMany(group => group.Editions))
        {
            builder.AppendLine("---");
            builder.AppendLine();
            builder.Append(BuildPublicMarkdown(baseUri, post));
            builder.AppendLine();
        }

        return builder.ToString();
    }

    public static string BuildRssFeedXml(string baseUri, IReadOnlyList<PublicReadingDocument> posts)
    {
        XNamespace atom = "http://www.w3.org/2005/Atom";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        var channelUpdatedAt = posts.Count == 0 ? (DateTime?)null : posts.Max(post => NormalizeUtc(post.UpdatedAt));
        var forum = IsForumOrigin(baseUri);

        var document = new XDocument(
            new XElement("rss",
                new XAttribute("version", "2.0"),
                new XAttribute(XNamespace.Xmlns + "atom", atom.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "dc", dc.NamespaceName),
                new XElement("channel",
                    new XElement("title", forum ? ForumFeedTitle : PublicFeedTitle),
                    new XElement("link", EscapedAbsoluteUrl(baseUri, "/")),
                    new XElement("description", forum ? ForumFeedDescription : PublicFeedDescription),
                    channelUpdatedAt is { } modified ? new XElement("lastBuildDate", FormatRfc1123(modified)) : null,
                    new XElement(atom + "link",
                        new XAttribute("href", EscapedAbsoluteUrl(baseUri, "/feed.xml")),
                        new XAttribute("rel", "self"),
                        new XAttribute("type", "application/rss+xml")),
                    posts.Select(post =>
                    {
                        var postUrl = EscapedAbsoluteUrl(baseUri, post.HtmlPath);
                        return new XElement("item",
                            new XElement("title", post.Title),
                            new XAttribute(XNamespace.Xml + "lang", post.Language),
                            new XElement("link", postUrl),
                            new XElement("guid", new XAttribute("isPermaLink", "true"), EscapedAbsoluteUrl(baseUri, post.Path)),
                            new XElement("description", NormalizePlainText(post.Summary, 500)),
                            new XElement(dc + "creator", post.Author),
                            new XElement("pubDate", FormatRfc1123(post.PublishedAt)),
                            post.Tags.Select(tag => new XElement("category", tag)));
                    }))));

        return document.ToString(SaveOptions.DisableFormatting);
    }

    public static string BuildAtomFeedXml(string baseUri, IReadOnlyList<PublicReadingDocument> posts)
    {
        XNamespace atom = "http://www.w3.org/2005/Atom";
        var feedUpdatedAt = posts.Count == 0
            ? DateTime.UnixEpoch
            : posts.Max(post => NormalizeUtc(post.UpdatedAt));
        var forum = IsForumOrigin(baseUri);

        var document = new XDocument(
            new XElement(atom + "feed",
                new XElement(atom + "id", EscapedAbsoluteUrl(baseUri, "/")),
                new XElement(atom + "title", forum ? ForumFeedTitle : PublicFeedTitle),
                new XElement(atom + "subtitle", forum ? ForumFeedDescription : PublicFeedDescription),
                new XElement(atom + "updated", FormatDateTime(feedUpdatedAt)),
                new XElement(atom + "link",
                    new XAttribute("href", EscapedAbsoluteUrl(baseUri, "/")),
                    new XAttribute("rel", "alternate"),
                    new XAttribute("type", "text/html")),
                new XElement(atom + "link",
                    new XAttribute("href", EscapedAbsoluteUrl(baseUri, "/atom.xml")),
                    new XAttribute("rel", "self"),
                    new XAttribute("type", "application/atom+xml")),
                new XElement(atom + "generator", SiteName),
                posts.Select(post =>
                {
                    var postUrl = EscapedAbsoluteUrl(baseUri, post.HtmlPath);
                    return new XElement(atom + "entry",
                        new XAttribute(XNamespace.Xml + "lang", post.Language),
                        new XElement(atom + "id", EscapedAbsoluteUrl(baseUri, post.Path)),
                        new XElement(atom + "title", post.Title),
                        new XElement(atom + "link",
                            new XAttribute("href", postUrl),
                            new XAttribute("rel", "alternate"),
                            new XAttribute("type", "text/html")),
                        new XElement(atom + "link",
                            new XAttribute("href", EscapedAbsoluteUrl(baseUri, post.MarkdownPath)),
                            new XAttribute("rel", "alternate"),
                            new XAttribute("type", "text/markdown")),
                        new XElement(atom + "published", FormatDateTime(post.PublishedAt)),
                        new XElement(atom + "updated", FormatDateTime(post.UpdatedAt)),
                        new XElement(atom + "author",
                            new XElement(atom + "name", post.Author),
                            post.AuthorPath is { } author ? new XElement(atom + "uri", EscapedAbsoluteUrl(baseUri, author)) : null),
                        new XElement(atom + "summary", new XAttribute("type", "text"), NormalizePlainText(post.Summary, 500)),
                        post.Tags.Select(tag => new XElement(atom + "category", new XAttribute("term", tag))));
                })));

        return document.ToString(SaveOptions.DisableFormatting);
    }

    public static string BuildJsonFeed(string baseUri, IReadOnlyList<PublicReadingDocument> posts)
    {
        var forum = IsForumOrigin(baseUri);
        var feed = new Dictionary<string, object?>
        {
            ["version"] = "https://jsonfeed.org/version/1.1",
            ["title"] = forum ? ForumFeedTitle : PublicFeedTitle,
            ["home_page_url"] = EscapedAbsoluteUrl(baseUri, "/"),
            ["feed_url"] = EscapedAbsoluteUrl(baseUri, "/feed.json"),
            ["description"] = forum ? ForumFeedDescription : PublicFeedDescription,
            ["items"] = posts.Select(post =>
            {
                var postUrl = EscapedAbsoluteUrl(baseUri, post.HtmlPath);
                var author = new Dictionary<string, string> { ["name"] = post.Author };
                if (post.AuthorPath is { } authorPath)
                {
                    author["url"] = EscapedAbsoluteUrl(baseUri, authorPath);
                }

                var item = new Dictionary<string, object>
                {
                    ["id"] = EscapedAbsoluteUrl(baseUri, post.Path),
                    ["url"] = postUrl,
                    ["title"] = post.Title,
                    ["language"] = post.Language,
                    ["_markdown_url"] = EscapedAbsoluteUrl(baseUri, post.MarkdownPath),
                    ["summary"] = NormalizePlainText(post.Summary, 500),
                    ["content_text"] = NormalizePlainText(post.Body, 2000),
                    ["date_published"] = FormatDateTime(post.PublishedAt),
                    ["date_modified"] = FormatDateTime(post.UpdatedAt),
                    ["authors"] = new[] { author },
                    ["tags"] = post.Tags
                };
                if (!string.IsNullOrWhiteSpace(post.ImageUrl))
                {
                    item["image"] = EscapedAbsoluteUrl(baseUri, post.ImageUrl);
                }

                return item;
            }).ToList()
        };

        return JsonSerializer.Serialize(feed, JsonOptions);
    }

    private static Dictionary<string, object?> SiteReference(string baseUri)
        => new()
        {
            ["@type"] = "WebSite",
            ["name"] = SiteName,
            ["url"] = EscapedAbsoluteUrl(baseUri, "/")
        };

    private static Dictionary<string, object?> PublicLogListItem(string baseUri, BlogPost post, int position)
    {
        var postUrl = EscapedAbsoluteUrl(baseUri, PostPath(post));
        return new Dictionary<string, object?>
        {
            ["@type"] = "ListItem",
            ["position"] = position,
            ["url"] = postUrl,
            ["item"] = new Dictionary<string, object?>
            {
                ["@type"] = "CreativeWork",
                ["name"] = post.Title,
                ["url"] = postUrl,
                ["description"] = post.Summary,
                ["image"] = string.IsNullOrWhiteSpace(post.ThumbnailUrl) ? null : EscapedAbsoluteUrl(baseUri, post.ThumbnailUrl),
                ["author"] = new Dictionary<string, object?>
                {
                    ["@type"] = "Person",
                    ["name"] = post.Author,
                    ["url"] = EscapedAbsoluteUrl(baseUri, WriterPath(post.Author))
                },
                ["datePublished"] = FormatDateTime(post.PublishedAt),
                ["dateModified"] = FormatDateTime(post.UpdatedAt),
                ["genre"] = "knowledge log",
                ["keywords"] = post.Tags,
                ["about"] = PublicLogTopics(baseUri, post),
                ["interactionStatistic"] = PublicLogInteractionStatistics(post),
                ["inLanguage"] = "ko-KR",
                ["isPartOf"] = SiteReference(baseUri)
            }
        };
    }

    private static List<Dictionary<string, object?>> PublicLogTopics(string baseUri, BlogPost post)
    {
        return post.Tags
            .Select(tag => TopicThing($"#{tag}", EscapedAbsoluteUrl(baseUri, $"/tag/{Uri.EscapeDataString(tag)}")))
            .Concat(post.Series.Select(series => TopicThing(series, EscapedAbsoluteUrl(baseUri, $"/series/{Uri.EscapeDataString(series)}"))))
            .ToList();
    }

    private static Dictionary<string, object?> TopicThing(string name, string url)
        => new()
        {
            ["@type"] = "Thing",
            ["name"] = name,
            ["url"] = url
        };

    private static List<Dictionary<string, object?>> PublicLogInteractionStatistics(BlogPost post)
        =>
        [
            InteractionCounter("https://schema.org/CommentAction", post.CommentCount),
            InteractionCounter("https://schema.org/LikeAction", post.LikeCount),
            InteractionCounter("https://schema.org/ViewAction", post.ViewCount)
        ];

    private static Dictionary<string, object?> InteractionCounter(string interactionType, int count)
        => new()
        {
            ["@type"] = "InteractionCounter",
            ["interactionType"] = interactionType,
            ["userInteractionCount"] = count
        };

    public static string BuildPublicMarkdown(string baseUri, PublicReadingDocument post)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"# {NormalizePlainText(post.Title, 160)}");
        builder.AppendLine();
        var forum = IsForumOrigin(baseUri);
        builder.AppendLine($"- {(forum ? "Public topic" : "Public log")}: {EscapedAbsoluteUrl(baseUri, post.HtmlPath)}");
        builder.AppendLine($"- Markdown version: {EscapedAbsoluteUrl(baseUri, post.MarkdownPath)}");
        builder.AppendLine($"- {(forum ? "Author" : "Slogger home")}: @{post.Author}");
        builder.AppendLine($"- Language: {post.Language}");
        builder.AppendLine($"- Published: {FormatDate(post.PublishedAt)}");
        builder.AppendLine($"- Updated: {FormatDate(post.UpdatedAt)}");
        if (post.ReadTimeMinutes is { } minutes)
        {
            builder.AppendLine($"- Reading span: {minutes} minutes");
        }
        if (post.Tags.Count > 0)
        {
            builder.AppendLine($"- Tags: {string.Join(", ", post.Tags.Select(tag => $"#{tag}"))}");
        }

        if (post.Series.Count > 0)
        {
            builder.AppendLine($"- Log series: {string.Join(", ", post.Series)}");
        }

        if (!string.IsNullOrWhiteSpace(post.ImageUrl))
        {
            builder.AppendLine($"- Representative image: {EscapedAbsoluteUrl(baseUri, post.ImageUrl)}");
        }

        if (!forum && !string.IsNullOrWhiteSpace(post.Summary))
        {
            builder.AppendLine();
            builder.AppendLine("## Summary");
            builder.AppendLine();
            builder.AppendLine(NormalizePlainText(post.Summary, 500));
        }
        builder.AppendLine();
        builder.AppendLine(forum ? "## Topic body" : "## Knowledge-Log Body");
        builder.AppendLine();
        builder.AppendLine(string.IsNullOrWhiteSpace(post.Body) ? "내용이 없습니다." : post.Body.Trim());
        builder.AppendLine();
        return builder.ToString();
    }

    public static string NormalizeDescription(string? value, int maxLength = 180)
    {
        var normalized = string.Join(' ', (value ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        if (string.IsNullOrWhiteSpace(normalized))
        {
            normalized = DefaultDescription;
        }

        return normalized.Length <= maxLength
            ? normalized
            : $"{normalized[..Math.Max(0, maxLength - 1)].TrimEnd()}…";
    }

    private static string SerializeJsonLd<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    private static string EnsureTrailingSlash(string value) => value.EndsWith("/", StringComparison.Ordinal) ? value : $"{value}/";

    private static string FormatDate(DateTime dateTime) => NormalizeUtc(dateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string FormatDateTime(DateTime dateTime) => NormalizeUtc(dateTime).ToString("O", CultureInfo.InvariantCulture);

    private static string FormatRfc1123(DateTime dateTime) => NormalizeUtc(dateTime).ToString("R", CultureInfo.InvariantCulture);

    private static DateTime NormalizeUtc(DateTime dateTime)
    {
        return dateTime.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)
            : dateTime.ToUniversalTime();
    }

    private static bool IsForumOrigin(string baseUri) => SlogsSite.IsForumHost(new Uri(baseUri).Host);

    private static void AppendTopicSection(StringBuilder builder, string heading, IEnumerable<(string Label, string Url, string Description)> items)
    {
        var list = items.ToList();
        if (list.Count == 0)
        {
            return;
        }

        builder.AppendLine();
        builder.AppendLine($"## {heading}");
        builder.AppendLine();
        foreach (var item in list)
        {
            AppendMarkdownLink(builder, item.Label, item.Url, item.Description);
        }
    }

    private static void AppendMarkdownLink(StringBuilder builder, string label, string url, string description)
    {
        builder.Append("- [");
        builder.Append(EscapeMarkdownLinkLabel(NormalizePlainText(label, 120)));
        builder.Append("](");
        builder.Append(url);
        builder.Append("): ");
        builder.AppendLine(NormalizePlainText(description, 320));
    }

    private static string NormalizePlainText(string? value, int maxLength)
    {
        var normalized = string.Join(' ', (value ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (normalized.Length <= maxLength)
        {
            return normalized;
        }

        return $"{normalized[..Math.Max(0, maxLength - 1)].TrimEnd()}…";
    }

    private static string EscapeMarkdownLinkLabel(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal)
            .Replace("]", "\\]", StringComparison.Ordinal);
}
