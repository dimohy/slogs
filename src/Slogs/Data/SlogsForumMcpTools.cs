using System.ComponentModel;
using Microsoft.AspNetCore.Authentication.Cookies;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Slogs.Data;

[McpServerToolType]
public sealed class SlogsForumMcpTools(IHttpContextAccessor httpContextAccessor, ForumService forumService)
{
    [McpServerTool(Name = "slogs_forum_publish_topic")]
    [Description("Publish a new public Markdown topic in the Slogs forum using a personal Slogs account. Call only when the user explicitly asks to publish. This creates a new topic every time. After an uncertain response, check the public board before retrying. Only forum administrators can publish announcements.")]
    public async Task<string> PublishTopicAsync(
        [Description("Forum board: showcase, vibe-coding, ai-practice, ai-news, or announcements (administrators only).")] string board,
        [Description("Topic title, up to 160 characters.")] string title,
        [Description("Public Markdown body, up to 20,000 characters.")] string markdown,
        CancellationToken cancellationToken,
        [Description("Set true to show an announcement at the top of the forum home and every board.")] bool pinned = false,
        [Description("Optional slug or URL of a public Slogs log to link from the topic.")] string? relatedLogSlug = null)
    {
        var (context, user) = RequirePersonalAccount();
        if (pinned && board != ForumBoards.Announcements)
        {
            throw new McpException("포럼 상단 고정은 공지 게시판에서만 사용할 수 있습니다.");
        }

        var result = await forumService.CreateAsync(new(board, title, markdown, relatedLogSlug, pinned), user, cancellationToken);
        if (result.Id is not Guid id)
        {
            throw new McpException(result.Error switch
            {
                "forbidden" => "운영팀만 포럼 공지를 올릴 수 있습니다.",
                "invalidBoard" => "포럼 게시판을 찾을 수 없습니다.",
                "invalidText" => "제목은 1~160자, 본문은 1~20,000자로 작성해 주세요.",
                "invalidLog" => "연결할 공개 슬로그를 찾을 수 없습니다.",
                _ => "포럼 글을 올리지 못했습니다."
            });
        }

        return TopicUrl(context, id);
    }

    [McpServerTool(Name = "slogs_forum_update_topic")]
    [Description("Update the title and Markdown of a public Slogs forum topic owned by the authenticated author. Use only when the user asks for a public change. Read /api/forum/topics/{id} first and pass the original title and body so concurrent edits are preserved. The address, replies and pin are kept.")]
    public async Task<string> UpdateTopicAsync(
        [Description("Forum topic ID from its public URL.")] Guid topicId,
        [Description("Updated title, up to 160 characters.")] string title,
        [Description("Updated Markdown body, up to 20,000 characters.")] string markdown,
        [Description("Current title from the topic response.")] string originalTitle,
        [Description("Current body from the topic response, without reformatting.")] string originalMarkdown,
        CancellationToken cancellationToken)
    {
        var (context, user) = RequirePersonalAccount();
        var result = await forumService.EditAsync(topicId, new(title, markdown, originalTitle, originalMarkdown), user, cancellationToken);
        if (result.Id is not Guid id)
        {
            throw new McpException(result.Error switch
            {
                "forbidden" => "작성자만 포럼 글을 수정할 수 있습니다.",
                "missing" => "수정할 포럼 글을 찾을 수 없습니다.",
                "invalidText" => "제목은 1~160자, 본문은 1~20,000자로 작성해 주세요.",
                "editConflict" => "다른 곳에서 이 글을 수정했습니다. 글을 다시 조회해 변경 내용을 확인해 주세요.",
                _ => "포럼 글을 수정하지 못했습니다."
            });
        }

        return TopicUrl(context, id);
    }

    private (HttpContext Context, AuthUser User) RequirePersonalAccount()
    {
        var context = httpContextAccessor.HttpContext;
        var principal = context?.User;
        if (context is null || principal?.Identity?.AuthenticationType != CookieAuthenticationDefaults.AuthenticationScheme ||
            SlogsAuthentication.TryCreateUser(principal) is not { } user)
        {
            throw new McpException("게시하거나 수정하려면 개인 Slogs 계정으로 인증해 주세요.");
        }

        return (context, user);
    }

    private static string TopicUrl(HttpContext context, Guid id)
    {
        var request = context.Request;
        var origin = SlogsSite.IsForumHost(request.Host.Host) || SlogsSite.IsSpaceHost(request.Host.Host)
            ? SlogsSite.ForumOrigin
            : $"{request.Scheme}://{request.Host}";
        return origin + ForumBoards.TopicPath(id);
    }
}
