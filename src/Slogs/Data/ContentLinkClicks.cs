using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Slogs.Data;

public sealed record ContentLinkPage(string Kind, Guid Id, string Language, int? Revision);
public sealed record ContentLinkClick(string Href, Guid? ReplyId);
public sealed record ContentLinkCount(string Href, Guid? ReplyId, long Count);

public sealed class ContentLinkClicks(
    IDbContextFactory<SlogsDbContext> posts,
    IDbContextFactory<ForumDbContext> forum)
{
    // Only aggregate counts survive a request. Deleting the source also removes its counters.
    public const string CreateTable = """
        CREATE TABLE IF NOT EXISTS "ContentLinkClicks" (
            "LinkKey" bytea PRIMARY KEY CHECK (octet_length("LinkKey") = 32),
            "PostId" uuid REFERENCES "Posts" ("Id") ON DELETE CASCADE,
            "TopicId" uuid REFERENCES "ForumTopics" ("Id") ON DELETE CASCADE,
            "ReplyId" uuid REFERENCES "ForumReplies" ("Id") ON DELETE CASCADE,
            "Clicks" bigint NOT NULL CHECK ("Clicks" > 0),
            CHECK (("PostId" IS NOT NULL) <> ("TopicId" IS NOT NULL)),
            CHECK ("ReplyId" IS NULL OR "TopicId" IS NOT NULL)
        );
        CREATE INDEX IF NOT EXISTS "IX_ContentLinkClicks_Post" ON "ContentLinkClicks" ("PostId") WHERE "PostId" IS NOT NULL;
        CREATE INDEX IF NOT EXISTS "IX_ContentLinkClicks_Topic" ON "ContentLinkClicks" ("TopicId") WHERE "TopicId" IS NOT NULL;
        CREATE INDEX IF NOT EXISTS "IX_ContentLinkClicks_Reply" ON "ContentLinkClicks" ("ReplyId") WHERE "ReplyId" IS NOT NULL;
        """;

    private sealed record Row(byte[] LinkKey, Guid? ReplyId, long Clicks);
    private sealed record Source(Guid? ReplyId, string Body);

    public async Task<ContentLinkCount[]> ReadAsync(ContentLinkPage page, CancellationToken ct)
    {
        await using var db = await posts.CreateDbContextAsync(ct);
        var query = page.Kind == "post"
            ? db.Database.SqlQuery<Row>($"SELECT \"LinkKey\", \"ReplyId\", \"Clicks\" FROM \"ContentLinkClicks\" WHERE \"PostId\" = {page.Id}")
            : db.Database.SqlQuery<Row>($"SELECT \"LinkKey\", \"ReplyId\", \"Clicks\" FROM \"ContentLinkClicks\" WHERE \"TopicId\" = {page.Id}");
        var rows = await query.ToArrayAsync(ct);
        if (rows.Length == 0) return [];

        // Match against the public edition being read, so removed links and private content never surface.
        var counts = rows.ToDictionary(row => Convert.ToHexString(row.LinkKey), row => row.Clicks);
        var sources = await SourcesAsync(db, page, rows.Any(row => row.ReplyId is null),
            rows.Where(row => row.ReplyId.HasValue).Select(row => row.ReplyId!.Value).Distinct().ToArray(), ct);
        var result = new List<ContentLinkCount>();
        foreach (var source in sources)
        {
            foreach (var href in MarkdownRenderer.LinkDestinations(source.Body).Distinct(StringComparer.Ordinal))
            {
                if (Destination(page, href) is { } target &&
                    counts.TryGetValue(Convert.ToHexString(Key(page, source.ReplyId, target)), out var count))
                    result.Add(new(href, source.ReplyId, count));
            }
        }
        return result.ToArray();
    }

    public async Task<long?> RecordAsync(ContentLinkPage page, ContentLinkClick click, CancellationToken ct)
    {
        if (Destination(page, click.Href) is not { } requested) return null;
        await using var db = await posts.CreateDbContextAsync(ct);
        var sources = await SourcesAsync(db, page, click.ReplyId is null, click.ReplyId is Guid reply ? [reply] : [], ct);
        if (sources.SingleOrDefault() is not { } source || source.ReplyId != click.ReplyId ||
            !MarkdownRenderer.LinkDestinations(source.Body).Any(href => Destination(page, href) == requested))
            return null;

        var key = Key(page, source.ReplyId, requested);
        Guid? postId = page.Kind == "post" ? page.Id : null;
        Guid? topicId = page.Kind == "topic" ? page.Id : null;
        var values = await db.Database.SqlQuery<long>($"""
            INSERT INTO "ContentLinkClicks" ("LinkKey", "PostId", "TopicId", "ReplyId", "Clicks")
            VALUES ({key}, {postId}, {topicId}, {source.ReplyId}, 1)
            ON CONFLICT ("LinkKey") DO UPDATE SET "Clicks" = "ContentLinkClicks"."Clicks" + 1
            RETURNING "Clicks" AS "Value"
            """).ToArrayAsync(ct);
        return values.Single();
    }

    private async Task<List<Source>> SourcesAsync(SlogsDbContext db, ContentLinkPage page, bool includeBody,
        Guid[] replyIds, CancellationToken ct)
    {
        if (page.Kind == "post")
        {
            var visible = BlogService.PublicSitemapPosts(db).Where(post => post.Id == page.Id);
            var body = page.Revision is int number
                ? visible.Where(post => post.Revisions.Any(r => r.RevisionNumber == number) || number == 1 && !post.Revisions.Any())
                    .Select(post => post.Revisions.Where(r => r.RevisionNumber == number).Select(r => r.Body).FirstOrDefault() ?? post.Body)
                : visible.Select(post => post.Translations.Where(t => post.Language != null && !t.IsDraft && t.Language == page.Language)
                    .Select(t => t.Body).FirstOrDefault() ?? post.Body);
            return await body.Select(value => new Source(null, value)).ToListAsync(ct);
        }

        await using var topics = await forum.CreateDbContextAsync(ct);
        var thread = topics.Topics.Where(topic => topic.Id == page.Id && !topic.Hidden && topic.TranslationOfId == null);
        var sources = new List<Source>();
        if (includeBody)
        {
            var body = await thread.Select(topic => topic.Translations.Where(t => topic.Language != null && !t.Hidden && t.Language == page.Language)
                .Select(t => t.Body).FirstOrDefault() ?? topic.Body).SingleOrDefaultAsync(ct);
            if (body is not null) sources.Add(new(null, body));
        }
        if (replyIds.Length > 0)
        {
            var replies = await thread.SelectMany(topic => topic.Replies)
                .Where(r => r.IsMarkdown && replyIds.Contains(r.Id))
                .Select(r => new { r.Id, r.Body, r.EditionsJson }).ToArrayAsync(ct);
            sources.AddRange(replies.Select(r => new Source(r.Id, ContentLanguage.Translation(r.EditionsJson, page.Language) ?? r.Body)));
        }
        return sources;
    }

    private static byte[] Key(ContentLinkPage page, Guid? replyId, string destination) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{page.Kind}/{page.Id:D}/{replyId:D}\n{destination}"));

    public static string? Destination(ContentLinkPage page, string? href)
    {
        if (string.IsNullOrWhiteSpace(href) || href.Length > 8192 || href.TrimStart().StartsWith('#')) return null;
        var origin = page.Kind == "topic" ? SlogsSite.ForumOrigin : SlogsSite.SpaceOrigin;
        if (!Uri.TryCreate(new Uri(origin), href.Trim(), out var url) ||
            url.Scheme is not ("http" or "https") || url.UserInfo.Length > 0) return null;
        // ForumTopic adds the reading language to the related Space link.
        if (page.Kind == "topic" && url.Host is SlogsSite.SpaceHost or SlogsSite.ForumHost &&
            url.AbsolutePath.StartsWith("/@", StringComparison.Ordinal) && url.Query == "?lang=" + page.Language)
            return url.GetLeftPart(UriPartial.Path) + url.Fragment;
        return url.AbsoluteUri;
    }
}
