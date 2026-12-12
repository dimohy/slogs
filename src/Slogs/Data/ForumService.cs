using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace Slogs.Data;

public sealed class ForumService(
    IDbContextFactory<ForumDbContext> forumFactory,
    IDbContextFactory<SlogsDbContext> logFactory,
    IHttpContextAccessor context,
    ContentLanguage contentLanguage) : IForumQueries
{
    private const int PageSize = 24;
    private const int TitleLimit = 160;
    private const int TopicLimit = 20000;
    private const int ReplyLimit = 4000;
    private const int ReportLimit = 500;

    private static Expression<Func<ForumTopicRecord, ForumTopicSummary>> Summary(string language) => topic =>
        new(topic.Id, topic.Board, topic.Translations.Where(translation => !translation.Hidden && translation.Language == language)
            .Select(translation => translation.Title).FirstOrDefault() ?? topic.Title, topic.Author, topic.CreatedAt, topic.LastActivity,
            topic.Replies.Count, topic.AcceptedReplyId != null, topic.Closed, topic.ViewCount);

    private AuthUser? Actor => SlogsAuthentication.TryCreateUser(context.HttpContext?.User);

    public async Task<ForumListing> ListAsync(string? board, string? query, bool newest, int page, CancellationToken cancellationToken = default)
    {
        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        var language = contentLanguage.Current;
        var visible = db.Topics.AsNoTracking().Where(topic => !topic.Hidden && topic.TranslationOfId == null);
        var notice = await visible
            .Where(topic => topic.Board == ForumBoards.Announcements && topic.Pinned)
            .OrderByDescending(topic => topic.CreatedAt).ThenByDescending(topic => topic.Id)
            .Select(topic => new ForumNotice(topic.Id, topic.Translations
                .Where(translation => !translation.Hidden && translation.Language == language)
                .Select(translation => translation.Title).FirstOrDefault() ?? topic.Title))
            .FirstOrDefaultAsync(cancellationToken);
        var topics = visible.Where(topic => topic.Board != ForumBoards.Announcements);

        if (!string.IsNullOrEmpty(board))
        {
            topics = visible.Where(topic => topic.Board == board);
        }

        var search = query?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            var pattern = "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            topics = topics.Where(topic => EF.Functions.ILike(topic.Title, pattern, "\\")
                || EF.Functions.ILike(topic.Body, pattern, "\\")
                || topic.Translations.Any(translation => !translation.Hidden &&
                    (EF.Functions.ILike(translation.Title, pattern, "\\") || EF.Functions.ILike(translation.Body, pattern, "\\"))));
        }

        var skip = (Math.Clamp(page, 1, 50000) - 1) * PageSize;
        var results = await topics
            .OrderByDescending(topic => newest ? topic.CreatedAt : topic.LastActivity)
            .ThenByDescending(topic => topic.Id)
            .Skip(skip).Take(PageSize + 1).Select(Summary(language)).ToArrayAsync(cancellationToken);
        ForumPeek? peek = null;
        if (page == 1 && results.Length > 0 && string.IsNullOrWhiteSpace(query))
        {
            var first = results[0].Id;
            var row = await visible.Where(item => item.Id == first).Select(item => new
            {
                item.RelatedPostId,
                Reply = item.Replies.OrderByDescending(reply => reply.CreatedAt).ThenByDescending(reply => reply.Id)
                    .Select(reply => new { reply.Id, reply.Author, reply.Body, reply.EditionsJson, reply.CreatedAt, reply.ParentId, reply.IsFollowUp, reply.IsMarkdown })
                    .FirstOrDefault()
            }).SingleOrDefaultAsync(cancellationToken);
            if (row is not null)
            {
                var log = await GetPublicLogAsync(row.RelatedPostId, cancellationToken);
                if (row.Reply is not null || log is not null)
                {
                    var r = row.Reply;
                    peek = new(first, r is null ? null : new ForumReply(r.Id, r.Author,
                        ContentLanguage.Translation(r.EditionsJson, language) ?? r.Body, r.CreatedAt, r.ParentId, r.IsFollowUp, r.IsMarkdown), log);
                }
            }
        }

        return new ForumListing(notice, results[..Math.Min(results.Length, PageSize)], results.Length > PageSize, peek);
    }

    internal static IQueryable<ForumTopicRecord> PublicSitemapTopics(ForumDbContext db)
        => db.Topics.AsNoTracking().Where(topic => !topic.Hidden && topic.TranslationOfId == null);

    public async Task<int> CountPublicSitemapTopicsAsync(CancellationToken cancellationToken)
    {
        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        return await PublicSitemapTopics(db).CountAsync(cancellationToken);
    }

    public async Task<SitemapEntry[]> GetPublicSitemapEntriesAsync(int count, CancellationToken cancellationToken, int skip = 0)
    {
        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        var topics = await PublicSitemapTopics(db).OrderBy(topic => topic.CreatedAt).ThenBy(topic => topic.Id)
            .Skip(skip).Take(count)
            .Select(topic => new { topic.Id, topic.Language, Translations = topic.Translations
                .Where(row => !row.Hidden && topic.Language != null).Select(row => row.Language).ToArray() })
            .ToArrayAsync(cancellationToken);

        return topics.SelectMany(topic => SeoMetadata.PublicEditionEntries(new(ForumBoards.TopicPath(topic.Id)),
            PostLanguages.Registered(topic.Language ?? PostLanguages.Korean, topic.Translations))).ToArray();
    }

    public async Task<ForumTopicDetail?> TopicAsync(Guid id, CancellationToken cancellationToken = default, bool localize = true, string? language = null)
    {
        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        var allowHidden = Actor?.IsAdmin == true;
        if (localize)
        {
            id = await db.Topics.AsNoTracking().Where(topic => topic.Id == id && !topic.Hidden)
                .Select(topic => topic.TranslationOfId).SingleOrDefaultAsync(cancellationToken) ?? id;
        }
        var topic = await db.Topics.AsNoTracking()
            .Include(value => value.Replies.OrderBy(reply => reply.CreatedAt).ThenBy(reply => reply.Id))
            .SingleOrDefaultAsync(value => value.Id == id && (!value.Hidden || allowHidden), cancellationToken);
        if (topic is null)
        {
            return null;
        }

        var preferred = contentLanguage.For(language);
        var original = topic.Language ?? PostLanguages.Korean;
        var translations = localize && topic.Language is not null ? await db.Topics.AsNoTracking()
            .Where(translation => translation.TranslationOfId == topic.Id && !translation.Hidden).ToArrayAsync(cancellationToken) : [];
        var text = translations.FirstOrDefault(translation => translation.Language == preferred) ?? topic;
        var selected = localize ? text.Language ?? original : topic.Language;
        var choices = localize ? PostLanguages.Registered(original, translations.Select(translation => translation.Language)) : null;
        var manualChoice = PostLanguages.ManualChoice(language);
        var log = await GetPublicLogAsync(topic.RelatedPostId, cancellationToken, manualChoice == selected ? manualChoice : null);

        Guid? canonicalTopicId = null;
        Dictionary<string, Guid>? editableTranslations = null;
        if (!localize && topic.Language is not null && ForumBoards.CanEditTopic(Actor, topic.Author, topic.Board, topic.Hidden))
        {
            canonicalTopicId = topic.TranslationOfId ?? topic.Id;
            editableTranslations = await db.Topics.AsNoTracking()
                .Where(edition => !edition.Hidden && edition.Author == topic.Author && edition.Language != null
                    && (edition.Id == canonicalTopicId || edition.TranslationOfId == canonicalTopicId))
                .ToDictionaryAsync(edition => edition.Language!, edition => edition.Id, cancellationToken);
        }

        return new ForumTopicDetail(
            new(topic.Id, topic.Board, text.Title, topic.Author, topic.CreatedAt, topic.LastActivity,
                topic.Replies.Count, topic.AcceptedReplyId.HasValue, topic.Closed, topic.ViewCount),
            text.Body,
            topic.Replies.Select(reply => new ForumReply(reply.Id, reply.Author,
                (localize ? ContentLanguage.Translation(reply.EditionsJson, preferred) : null) ?? reply.Body,
                reply.CreatedAt, reply.ParentId, reply.IsFollowUp, reply.IsMarkdown)).ToArray(),
            topic.AcceptedReplyId, log, topic.Pinned, topic.Hidden, selected, choices, canonicalTopicId, editableTranslations);
    }

    public async Task<ForumTopicSummary[]> RelatedTopicsAsync(Guid postId, CancellationToken cancellationToken = default, string? language = null)
    {
        await using var logs = await logFactory.CreateDbContextAsync(cancellationToken);
        if (!await logs.Posts.AnyAsync(post => post.Id == postId && !post.IsDraft, cancellationToken))
        {
            return [];
        }

        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        return await db.Topics.AsNoTracking().Where(topic => topic.RelatedPostId == postId && !topic.Hidden && topic.TranslationOfId == null)
            .OrderByDescending(topic => topic.LastActivity).ThenByDescending(topic => topic.Id).Take(12)
            .Select(Summary(contentLanguage.For(language))).ToArrayAsync(cancellationToken);
    }

    public async Task<ForumTopicView?> RecordViewAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        var publicTopic = db.Topics.Where(topic => topic.Id == id && !topic.Hidden && topic.TranslationOfId == null);
        var changed = await publicTopic.ExecuteUpdateAsync(update => update.SetProperty(topic => topic.ViewCount,
            topic => topic.ViewCount + 1), cancellationToken);
        if (changed == 0) return null;
        return await publicTopic.Select(topic => new ForumTopicView(topic.ViewCount)).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<ForumInboxItem[]> InboxAsync(CancellationToken cancellationToken = default)
    {
        if (Actor is not { } user)
        {
            return [];
        }

        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        var items = from reply in db.Replies.AsNoTracking()
                    join topic in db.Topics.AsNoTracking() on reply.TopicId equals topic.Id
                    where !topic.Hidden && reply.Author != user.UserName
                        && (topic.Author == user.UserName
                            || db.Replies.Any(parent => parent.Id == reply.ParentId && parent.Author == user.UserName))
                    orderby reply.CreatedAt descending, reply.Id descending
                    select new { TopicId = topic.Id, ReplyId = reply.Id, Title = topic.Translations.Where(t => !t.Hidden && t.Language == contentLanguage.Current)
                        .Select(t => t.Title).FirstOrDefault() ?? topic.Title, reply.Author, reply.Body, reply.EditionsJson, reply.CreatedAt, reply.IsMarkdown };
        var rows = await items.Take(50).ToArrayAsync(cancellationToken);
        return rows.Select(r => new ForumInboxItem(r.TopicId, r.ReplyId, r.Title, r.Author,
            ContentLanguage.Translation(r.EditionsJson, contentLanguage.Current) ?? r.Body, r.CreatedAt, r.IsMarkdown)).ToArray();
    }

    public async Task<ForumReportItem[]> ReportsAsync(CancellationToken cancellationToken = default)
    {
        if (Actor?.IsAdmin != true)
        {
            return [];
        }

        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        var reports = from report in db.Reports.AsNoTracking()
                      join topic in db.Topics.AsNoTracking() on report.TopicId equals topic.Id
                      where report.ResolvedAt == null
                      orderby report.CreatedAt, report.Id
                      select new ForumReportItem(report.Id, topic.Id, topic.Title, report.Reporter, report.Reason, report.CreatedAt);
        return await reports.Take(100).ToArrayAsync(cancellationToken);
    }

    public async Task<ForumWriteResult> CreateAsync(ForumCreateRequest request, AuthUser user, CancellationToken cancellationToken)
    {
        var title = request.Title?.Trim() ?? "";
        var body = request.Body?.Trim() ?? "";
        if (!HasValidTopicText(title, body))
        {
            return new(null, "invalidText");
        }

        if (request.Board == ForumBoards.Announcements ? !user.IsAdmin : ForumBoards.Find(request.Board) is null)
        {
            return new(null, request.Board == ForumBoards.Announcements ? "forbidden" : "invalidBoard");
        }

        Guid? relatedPostId = null;
        if (!string.IsNullOrWhiteSpace(request.RelatedLogSlug))
        {
            var logReference = ParseLogReference(request.RelatedLogSlug);
            if (logReference is null)
            {
                return new(null, "invalidLog");
            }

            var (slug, author) = logReference.Value;
            await using var logs = await logFactory.CreateDbContextAsync(cancellationToken);
            relatedPostId = await logs.Posts.AsNoTracking()
                .Where(post => post.Slug == slug && !post.IsDraft && (author == null || post.Author == author))
                .Select(post => (Guid?)post.Id).SingleOrDefaultAsync(cancellationToken);
            if (relatedPostId is null)
            {
                return new(null, "invalidLog");
            }
        }

        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTime.UtcNow;
        var topic = new ForumTopicRecord
        {
            Id = Guid.NewGuid(), Author = user.UserName, Board = request.Board, Title = title, Body = body,
            CreatedAt = now, LastActivity = now, RelatedPostId = relatedPostId,
            Pinned = request.Board == ForumBoards.Announcements && request.Pinned
        };
        db.Topics.Add(topic);
        await db.SaveChangesAsync(cancellationToken);
        return new(topic.Id);
    }

    public async Task<ForumWriteResult> EditAsync(Guid id, ForumEditRequest request, AuthUser user, CancellationToken cancellationToken)
    {
        var title = request.Title?.Trim() ?? "";
        var body = request.Body?.Trim() ?? "";
        if (!HasValidTopicText(title, body))
        {
            return new(null, "invalidText");
        }

        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var topic = await LockTopicAsync(db, id, cancellationToken);
        if (topic is null || topic.Hidden)
        {
            return new(null, "missing");
        }

        if (!ForumBoards.CanEditTopic(user, topic.Author, topic.Board, topic.Hidden))
        {
            return new(null, "forbidden");
        }

        if (topic.Title == title && topic.Body == body)
        {
            return new(id);
        }

        if (topic.Title != request.OriginalTitle || topic.Body != request.OriginalBody)
        {
            return new(null, "editConflict");
        }

        topic.Title = title;
        topic.Body = body;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(id);
    }

    private static bool HasValidTopicText(string title, string body) =>
        title.Length is > 0 and <= TitleLimit && body.Length is > 0 and <= TopicLimit
        && !title.Contains('\0') && !body.Contains('\0');

    public async Task<ForumWriteResult> ReplyAsync(Guid id, ForumReplyRequest request, AuthUser user, CancellationToken cancellationToken)
    {
        var body = request.Body ?? "";
        if (string.IsNullOrWhiteSpace(body) || body.Length > ReplyLimit || body.Contains('\0'))
        {
            return new(null, "invalidText");
        }

        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var topic = await LockTopicAsync(db, id, cancellationToken);
        if (topic is null || topic.Hidden)
        {
            return new(null, "missing");
        }

        if (topic.Closed)
        {
            return new(null, "closed");
        }

        if (request.IsFollowUp)
        {
            if (!string.Equals(topic.Author, user.UserName, StringComparison.Ordinal))
            {
                return new(null, "forbidden");
            }

            if (request.ParentId is not null)
            {
                return new(null, "invalidReply");
            }
        }

        if (request.ParentId is Guid parentId
            && !await db.Replies.AnyAsync(reply => reply.Id == parentId && reply.TopicId == id, cancellationToken))
        {
            return new(null, "invalidReply");
        }

        var now = DateTime.UtcNow;
        var reply = new ForumReplyRecord
        {
            Id = Guid.NewGuid(), TopicId = id, ParentId = request.ParentId,
            Author = user.UserName, Body = body, CreatedAt = now, IsFollowUp = request.IsFollowUp, IsMarkdown = true
        };
        topic.LastActivity = now > topic.LastActivity ? now : topic.LastActivity;
        db.Replies.Add(reply);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(reply.Id);
    }

    public async Task<ForumWriteResult> AcceptAsync(Guid id, ForumAcceptRequest request, AuthUser user, CancellationToken cancellationToken)
    {
        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var topic = await LockTopicAsync(db, id, cancellationToken);
        if (topic is null || topic.Hidden)
        {
            return new(null, "missing");
        }

        if (topic.Board != ForumBoards.VibeCoding || (topic.Author != user.UserName && !user.IsAdmin))
        {
            return new(null, "forbidden");
        }

        if (request.ReplyId is Guid replyId
            && !await db.Replies.AnyAsync(reply => reply.Id == replyId && reply.TopicId == id && reply.Author != topic.Author, cancellationToken))
        {
            return new(null, "invalidReply");
        }

        topic.AcceptedReplyId = request.ReplyId;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(id);
    }

    public async Task<ForumWriteResult> ModerateAsync(Guid id, ForumModerationRequest request, AuthUser user, CancellationToken cancellationToken)
    {
        if (!user.IsAdmin)
        {
            return new(null, "forbidden");
        }

        if (ForumBoards.Find(request.Board) is null && request.Board != ForumBoards.Announcements)
        {
            return new(null, "invalidBoard");
        }

        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var topic = await LockTopicAsync(db, id, cancellationToken);
        if (topic is null)
        {
            return new(null, "missing");
        }

        topic.Board = request.Board;
        topic.Closed = request.Closed;
        topic.Hidden = request.Hidden;
        topic.Pinned = request.Pinned && request.Board == ForumBoards.Announcements;
        if (request.Board != ForumBoards.VibeCoding)
        {
            topic.AcceptedReplyId = null;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(id);
    }

    public async Task<ForumWriteResult> ReportAsync(Guid id, ForumReportRequest request, AuthUser user, CancellationToken cancellationToken)
    {
        var reason = request.Reason?.Trim() ?? "";
        if (reason.Length is 0 or > ReportLimit)
        {
            return new(null, "invalidText");
        }

        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        var added = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "ForumReports" ("Id", "TopicId", "Reporter", "Reason", "CreatedAt")
            SELECT {Guid.NewGuid()}, "Id", {user.UserName}, {reason}, {DateTime.UtcNow}
            FROM "ForumTopics" WHERE "Id" = {id} AND NOT "Hidden"
            ON CONFLICT ("TopicId", "Reporter") DO NOTHING
            """, cancellationToken);
        if (added == 0 && !await db.Reports.AnyAsync(report => report.TopicId == id && report.Reporter == user.UserName, cancellationToken))
        {
            return new(null, "missing");
        }

        return new(id);
    }

    public async Task<ForumWriteResult> ResolveReportAsync(Guid id, AuthUser user, CancellationToken cancellationToken)
    {
        if (!user.IsAdmin)
        {
            return new(null, "forbidden");
        }

        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        var updated = await db.Reports.Where(report => report.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(report => report.ResolvedAt, DateTime.UtcNow), cancellationToken);
        return updated == 1 ? new(id) : new(null, "missing");
    }

    private async Task<ForumRelatedLog?> GetPublicLogAsync(Guid? postId, CancellationToken cancellationToken, string? manualLanguage = null)
    {
        if (postId is null)
        {
            return null;
        }

        await using var logs = await logFactory.CreateDbContextAsync(cancellationToken);
        var language = contentLanguage.For(manualLanguage);
        return await logs.Posts.AsNoTracking().Where(post => post.Id == postId && !post.IsDraft)
            .Select(post => new ForumRelatedLog(post.Id, post.Author, post.Slug,
                post.Translations.Where(translation => !translation.IsDraft && translation.Language == language)
                    .Select(translation => translation.Title).FirstOrDefault() ?? post.Title))
            .SingleOrDefaultAsync(cancellationToken);
    }

    private static Task<ForumTopicRecord?> LockTopicAsync(ForumDbContext db, Guid id, CancellationToken cancellationToken)
        => db.Topics.FromSql($"""SELECT * FROM "ForumTopics" WHERE "Id" = {id} FOR UPDATE""")
            .SingleOrDefaultAsync(cancellationToken);

    private static (string Slug, string? Author)? ParseLogReference(string reference)
    {
        var value = reference.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            && (SlogsSite.IsSpaceHost(uri.Host) || SlogsSite.IsForumHost(uri.Host)))
        {
            value = Uri.UnescapeDataString(uri.AbsolutePath);
        }

        if (value.StartsWith("/@", StringComparison.Ordinal))
        {
            var separator = value.IndexOf('/', 2);
            return separator > 2 && separator < value.Length - 1 ? (value[(separator + 1)..], value[2..separator]) : null;
        }

        if (value.StartsWith("/post/", StringComparison.OrdinalIgnoreCase))
        {
            value = value[6..];
        }

        return value.Length is > 0 and <= 160 && !value.Contains('/') && !value.Contains('\\') ? (value, null) : null;
    }
}
