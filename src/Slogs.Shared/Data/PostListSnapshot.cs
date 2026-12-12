namespace Slogs.Data;

/// <summary>List-only state for prerender hydration. Never use this projection for editing a post.</summary>
public static class PostListSnapshot
{
    public static BlogPost Create(BlogPost post) => new()
    {
        Id = post.Id,
        Title = post.Title,
        Language = post.Language,
        AvailableLanguages = [.. post.AvailableLanguages],
        CanonicalSlug = post.CanonicalSlug,
        DisplayLabels = new(post.DisplayLabels),
        Slug = post.Slug,
        Author = post.Author,
        Summary = post.Summary,
        ThumbnailUrl = string.IsNullOrWhiteSpace(post.ThumbnailUrl)
            ? MarkdownRenderer.FindFirstImage(post.Body)?.Url ?? string.Empty : post.ThumbnailUrl,
        // A list card never displays article/comment bodies. Sending them in persisted
        // state can exceed SignalR's 32 KiB inbound limit before the circuit starts.
        Body = string.Empty,
        PublishedAt = post.PublishedAt,
        UpdatedAt = post.UpdatedAt,
        IsDraft = post.IsDraft,
        ReadTimeMinutes = post.ReadTimeMinutes,
        ViewCount = post.ViewCount,
        Tags = [.. post.Tags],
        Series = [.. post.Series],
        LikedBy = [.. post.LikedBy],
        BookmarkedBy = [.. post.BookmarkedBy],
        Comments = post.Comments.Select(comment => new BlogComment
        {
            Id = comment.Id,
            ParentCommentId = comment.ParentCommentId,
            Author = comment.Author,
            AuthorNormalized = comment.AuthorNormalized,
            CreatedAt = comment.CreatedAt,
            UpdatedAt = comment.UpdatedAt
        }).ToList()
    };
}
