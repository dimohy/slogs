using Microsoft.EntityFrameworkCore;

namespace Slogs.Data;

public sealed class PublicCrawlerContent(
    IDbContextFactory<SlogsDbContext> blogFactory,
    IDbContextFactory<ForumDbContext> forumFactory)
{
    public async Task<PublicReadingGroup[]> LatestAsync(bool forum, int limit, CancellationToken cancellationToken)
    {
        if (forum)
        {
            await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
            var topics = await ForumGroups(db).OrderByDescending(topic => topic.CreatedAt).ThenBy(topic => topic.Id)
                .Take(limit).ToArrayAsync(cancellationToken);
            return topics.Select(ForumGroup).ToArray();
        }

        await using var blog = await blogFactory.CreateDbContextAsync(cancellationToken);
        var logs = await BlogGroups(blog).OrderByDescending(post => post.PublishedAt).ThenBy(post => post.Id)
            .Take(limit).ToArrayAsync(cancellationToken);
        return logs.Select(BlogGroup).ToArray();
    }

    public async Task<PublicReadingDocument?> ForumMarkdownAsync(Guid id, string? language, CancellationToken cancellationToken)
    {
        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        var topic = await ForumGroups(db).SingleOrDefaultAsync(topic => topic.Id == id, cancellationToken);
        return topic is null ? null : ForumGroup(topic).Select(language);
    }

    public async Task<PublicReadingDocument?> BlogMarkdownAsync(string slug, string? author, string? language,
        CancellationToken cancellationToken)
    {
        await using var db = await blogFactory.CreateDbContextAsync(cancellationToken);
        var normalizedSlug = slug.Trim().ToLowerInvariant();
        var address = await db.Posts.AsNoTracking()
            .Where(post => !post.IsDraft && (post.Slug == normalizedSlug || post.PreviousSlug == normalizedSlug))
            .Select(post => new { RootId = post.TranslationOfId ?? post.Id, post.TranslationOfId, post.Language })
            .FirstOrDefaultAsync(cancellationToken);
        if (address is null)
        {
            return null;
        }

        var log = await BlogGroups(db).SingleOrDefaultAsync(post => post.Id == address.RootId, cancellationToken);
        if (log is null || (author is not null && !log.Author.Equals(author, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return BlogGroup(log).Select(language ?? (address.TranslationOfId is not null ? address.Language : null));
    }

    private static IQueryable<ForumTopicRecord> ForumGroups(ForumDbContext db) =>
        ForumService.PublicSitemapTopics(db).Include(topic => topic.Translations.Where(edition => !edition.Hidden));

    private static IQueryable<PostRecord> BlogGroups(SlogsDbContext db) =>
        BlogService.PublicSitemapPosts(db).Include(post => post.Translations.Where(edition => !edition.IsDraft));

    private static PublicReadingGroup ForumGroup(ForumTopicRecord topic)
    {
        var path = ForumBoards.TopicPath(topic.Id);
        PublicReadingDocument ToDocument(ForumTopicRecord text) =>
            new(path, text.Title, topic.Author, MarkdownRenderer.ToPlainText(text.Body), text.Body,
                topic.CreatedAt, topic.LastActivity, text.Language ?? PostLanguages.Korean);
        return new(ToDocument(topic), topic.Language is null ? [] :
            topic.Translations.Where(edition => edition.Language is { } code
                && PostLanguages.Supported.Contains(code) && code != topic.Language)
                .Select(ToDocument).ToArray());
    }

    private static PublicReadingGroup BlogGroup(PostRecord post)
    {
        var path = SlogsSite.LogPath(post.Author, post.Slug);
        PublicReadingDocument ToDocument(PostRecord text) =>
            new(path, text.Title, post.Author, text.Summary, text.Body,
                post.PublishedAt, post.UpdatedAt, text.Language ?? PostLanguages.Korean)
            {
                AuthorPath = SeoMetadata.WriterPath(post.Author),
                Tags = BlogService.DeserializeList(post.TagsJson),
                Series = BlogService.DeserializeList(post.SeriesJson),
                ImageUrl = text.ThumbnailUrl,
                ReadTimeMinutes = text.ReadTimeMinutes
            };
        return new(ToDocument(post), post.Language is null ? [] :
            post.Translations.Where(edition => edition.Language is { } code
                && PostLanguages.Supported.Contains(code) && code != post.Language)
                .Select(ToDocument).ToArray());
    }
}
