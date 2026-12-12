namespace Slogs.Data;

public static class PublicCrawlerEndpoints
{
    private const string MarkdownType = "text/markdown; charset=utf-8";
    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];

    public static void MapPublicCrawlerContent(this IEndpointRouteBuilder routes)
    {
        routes.MapMethods("/llms.txt", ReadMethods, ReadIndex);
        routes.MapMethods("/.well-known/llms.txt", ReadMethods, ReadIndex);
        routes.MapMethods("/llms-full.txt", ReadMethods, ReadFullCollection);
        routes.MapMethods("/.well-known/llms-full.txt", ReadMethods, ReadFullCollection);
        routes.MapMethods("/feed.xml", ReadMethods, ReadRss);
        routes.MapMethods("/rss.xml", ReadMethods, ReadRss);
        routes.MapMethods("/atom.xml", ReadMethods, (HttpContext context, PublicCrawlerContent content) =>
            ReadFeed(context, content, SeoMetadata.BuildAtomFeedXml, "application/atom+xml; charset=utf-8"));
        routes.MapMethods("/feed.json", ReadMethods, (HttpContext context, PublicCrawlerContent content) =>
            ReadFeed(context, content, SeoMetadata.BuildJsonFeed, "application/feed+json; charset=utf-8"));
        routes.MapMethods("/forum/t/{id:guid}.md", ReadMethods, async (HttpContext context, PublicCrawlerContent content, Guid id, string? lang) =>
            ReadMarkdown(context, SlogsSite.ForumOrigin, await content.ForumMarkdownAsync(id, lang, context.RequestAborted)));
        routes.MapMethods("/@{author}/{slug}.md", ReadMethods, async (HttpContext context, PublicCrawlerContent content, string author, string slug, string? lang) =>
            ReadMarkdown(context, SlogsSite.SpaceOrigin, await content.BlogMarkdownAsync(slug, author, lang, context.RequestAborted)));
        routes.MapMethods("/post/{slug}.md", ReadMethods, async (HttpContext context, PublicCrawlerContent content, string slug, string? lang) =>
            ReadMarkdown(context, SlogsSite.SpaceOrigin, await content.BlogMarkdownAsync(slug, null, lang, context.RequestAborted)));
    }

    private static async Task<IResult> ReadIndex(HttpContext context, PublicCrawlerContent content, BlogService blog)
    {
        var origin = SlogsSite.SitemapOrigin(context.Request.Host.Host);
        var forum = origin == SlogsSite.ForumOrigin;
        var groups = await content.LatestAsync(forum, 100, context.RequestAborted);
        var markdown = forum ? SeoMetadata.BuildLlmsTxt(origin, groups)
            : SeoMetadata.BuildLlmsTxt(origin, groups, await blog.GetTagCloudAsync(40),
                await blog.GetSeriesCloudAsync(40), await blog.GetAuthorCloudAsync(40));
        return PublicText(context, markdown, MarkdownType);
    }

    private static async Task<IResult> ReadFullCollection(HttpContext context, PublicCrawlerContent content)
    {
        var origin = SlogsSite.SitemapOrigin(context.Request.Host.Host);
        var groups = await content.LatestAsync(origin == SlogsSite.ForumOrigin, 500, context.RequestAborted);
        return PublicText(context, SeoMetadata.BuildLlmsFullTxt(origin, groups), MarkdownType);
    }

    private static Task<IResult> ReadRss(HttpContext context, PublicCrawlerContent content) =>
        ReadFeed(context, content, SeoMetadata.BuildRssFeedXml, "application/rss+xml; charset=utf-8");

    private static async Task<IResult> ReadFeed(HttpContext context, PublicCrawlerContent content,
        Func<string, IReadOnlyList<PublicReadingDocument>, string> build, string mediaType)
    {
        var origin = SlogsSite.SitemapOrigin(context.Request.Host.Host);
        var groups = await content.LatestAsync(origin == SlogsSite.ForumOrigin, 100, context.RequestAborted);
        var documents = groups.Select(group => group.Original with { UseLanguageAddress = group.Translations.Count > 0 }).ToArray();
        return PublicText(context, build(origin, documents), mediaType);
    }

    private static IResult ReadMarkdown(HttpContext context, string origin, PublicReadingDocument? document)
    {
        if (document is null)
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.NotFound();
        }

        context.Response.Headers.ContentLanguage = document.Language;
        context.Response.Headers.Append("Link", $"<{SeoMetadata.EscapedAbsoluteUrl(origin, document.HtmlPath)}>; rel=\"canonical\"");
        return PublicText(context, SeoMetadata.BuildPublicMarkdown(origin, document), MarkdownType);
    }

    private static IResult PublicText(HttpContext context, string content, string mediaType)
    {
        context.Response.Headers.CacheControl = "public, max-age=600";
        return Results.Text(content, mediaType);
    }
}
