using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace Slogs.Data;

public sealed class TranslationRedirects(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        {
            var path = request.Path.Value ?? "";
            if (await ResolveAsync(context, path) is { } canonicalPath)
            {
                context.Response.Redirect(canonicalPath + request.QueryString.ToUriComponent(), permanent: true);
                return;
            }

            context.Response.OnStarting(() =>
            {
                if (context.Response.ContentType is { } mediaType &&
                    (mediaType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase)
                        || mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
                        || mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase)))
                {
                    context.Response.Headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.AcceptLanguage);
                    context.Response.Headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.Cookie);
                }

                return Task.CompletedTask;
            });
        }

        await next(context);
    }

    private static async Task<string?> ResolveAsync(HttpContext context, string path)
    {
        var cancellation = context.RequestAborted;
        const string topicPrefix = "/forum/t/";
        if (path.StartsWith(topicPrefix, StringComparison.OrdinalIgnoreCase) && Guid.TryParse(path[topicPrefix.Length..], out var topicId))
        {
            var factory = context.RequestServices.GetRequiredService<IDbContextFactory<ForumDbContext>>();
            await using var db = await factory.CreateDbContextAsync(cancellation);
            var canonicalId = await db.Topics.AsNoTracking()
                .Where(topic => topic.Id == topicId && !topic.Hidden && topic.TranslationOfId.HasValue)
                .Join(db.Topics.Where(topic => !topic.Hidden), item => item.TranslationOfId, topic => (Guid?)topic.Id,
                    (_, main) => (Guid?)main.Id).SingleOrDefaultAsync(cancellation);
            return canonicalId is Guid id ? ForumBoards.TopicPath(id) : null;
        }

        var parts = path.Split('/');
        if (parts.Length != 3 || !(parts[1].StartsWith('@') || parts[1].Equals("post", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var slug = parts[2].ToLowerInvariant();
        var author = parts[1].StartsWith('@') ? parts[1][1..].ToLowerInvariant() : null;
        var logs = context.RequestServices.GetRequiredService<IDbContextFactory<SlogsDbContext>>();
        await using var blog = await logs.CreateDbContextAsync(cancellation);
        var previous = await blog.Posts.AsNoTracking()
            .Where(post => !post.IsDraft && (author == null || post.Author == author))
            .Where(post => post.PreviousSlug == slug || post.Slug == slug && post.TranslationOfId.HasValue)
            .Select(post => (Guid?)(post.TranslationOfId ?? post.Id)).SingleOrDefaultAsync(cancellation);
        if (previous is not Guid postId) return null;

        var canonical = await blog.Posts.AsNoTracking().Where(post => post.Id == postId && !post.IsDraft)
            .Select(post => new { post.Author, post.Slug }).SingleOrDefaultAsync(cancellation);
        return canonical is null ? null : SlogsSite.LogPath(canonical.Author, canonical.Slug);
    }
}
