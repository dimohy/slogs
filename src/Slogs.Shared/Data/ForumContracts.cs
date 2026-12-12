namespace Slogs.Data;

public sealed record ForumBoard(string Key, string Title, string Description);

public static class ForumBoards
{
    public const string Announcements = "announcements";
    public const string VibeCoding = "vibe-coding";

    public static IReadOnlyList<ForumBoard> Public { get; } =
    [
        new("showcase", "내가 만든 앱·서비스", "직접 만든 앱, 게임, 도구를 소개하고 의견을 받아요."),
        new(VibeCoding, "바이브 코딩 질문·팁", "AI와 개발하면서 막힌 점과 해결 방법을 나눠요."),
        new("ai-practice", "AI 활용 사례", "업무나 창작에 AI를 써 본 과정과 결과를 나눠요."),
        new("ai-news", "AI 소식", "새 모델, 기능, 도구 소식을 원문과 함께 공유해요.")
    ];

    public static ForumBoard? Find(string? key) => Public.FirstOrDefault(board => board.Key == key);

    public static string BoardPath(string key) => "/forum/b/" + key;

    public static string TopicPath(Guid id) => $"/forum/t/{id:D}";

    public static string EditTopicPath(Guid id) => TopicPath(id) + "/edit";

    public static bool CanEditTopic(AuthUser? user, string author, string board, bool hidden) =>
        user is not null && !hidden && (board != Announcements || user.IsAdmin)
        && (user.UserName == author || user.CanExitAdminMode && user.AdminModeSourceUserName == author);
}

public sealed record ForumTopicSummary(
    Guid Id, string Board, string Title, string Author, DateTime CreatedAt, DateTime LastActivity,
    int ReplyCount, bool Resolved, bool Closed, long ViewCount = 0);

public sealed record ForumNotice(Guid Id, string Title);

public sealed record ForumReply(Guid Id, string Author, string Body, DateTime CreatedAt, Guid? ParentId, bool IsFollowUp = false, bool IsMarkdown = false);

public sealed record ForumRelatedLog(Guid Id, string Author, string Slug, string Title);

public sealed record ForumPeek(Guid TopicId, ForumReply? RecentReply, ForumRelatedLog? RelatedLog);

public sealed record ForumListing(ForumNotice? Notice, ForumTopicSummary[] Topics, bool HasMore, ForumPeek? Peek = null);

public sealed record ForumTopicDetail(
    ForumTopicSummary Topic, string Body, ForumReply[] Replies, Guid? AcceptedReplyId,
    ForumRelatedLog? RelatedLog, bool Pinned, bool Hidden, string? Language = null, string[]? AvailableLanguages = null,
    Guid? CanonicalTopicId = null, Dictionary<string, Guid>? EditableTranslations = null);

public sealed record ForumInboxItem(
    Guid TopicId, Guid ReplyId, string TopicTitle, string Author, string Body, DateTime CreatedAt, bool IsMarkdown = false);

public sealed record ForumReportItem(
    Guid Id, Guid TopicId, string TopicTitle, string Reporter, string Reason, DateTime CreatedAt);

public sealed record ForumCreateRequest(
    string Board, string Title, string Body, string? RelatedLogSlug, bool Pinned = false);

public sealed record ForumEditRequest(string Title, string Body, string OriginalTitle, string OriginalBody);

public sealed record ForumReplyRequest(string Body, Guid? ParentId, bool IsFollowUp = false);

public sealed record ForumAcceptRequest(Guid? ReplyId);

public sealed record ForumModerationRequest(string Board, bool Closed, bool Hidden, bool Pinned);

public sealed record ForumReportRequest(string Reason);

public sealed record ForumWriteResult(Guid? Id, string? Error = null);

public sealed record ForumTopicView(long ViewCount);

public interface IForumQueries
{
    Task<ForumListing> ListAsync(string? board, string? query, bool newest, int page, CancellationToken cancellationToken = default);
    Task<ForumTopicDetail?> TopicAsync(Guid id, CancellationToken cancellationToken = default, bool localize = true, string? language = null);
    Task<ForumTopicView?> RecordViewAsync(Guid id, CancellationToken cancellationToken = default);
    Task<ForumTopicSummary[]> RelatedTopicsAsync(Guid postId, CancellationToken cancellationToken = default, string? language = null);
    Task<ForumInboxItem[]> InboxAsync(CancellationToken cancellationToken = default);
    Task<ForumReportItem[]> ReportsAsync(CancellationToken cancellationToken = default);
}
