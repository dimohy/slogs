using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Slogs.Data;

public static class ContentLinkEndpoints
{
    private const string Writes = "content-link-clicks";

    public static void AddContentLinkClicks(this IServiceCollection services)
    {
        services.AddScoped<ContentLinkClicks>();
        services.AddRateLimiter(options => options.AddPolicy(Writes, context =>
            RateLimitPartition.GetSlidingWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 120, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0
            })));
    }

    public static void MapContentLinkClicks(this IEndpointRouteBuilder app)
    {
        var links = app.MapGroup("/api/link-clicks/{kind}/{id:guid}");
        links.MapGet("", async (string kind, Guid id, string lang, int? revision, HttpResponse response,
            ContentLinkClicks service, CancellationToken ct) =>
        {
            if (Page(kind, id, lang, revision) is not { } page) return Results.BadRequest();
            response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.ReadAsync(page, ct));
        });
        links.MapPost("", async (string kind, Guid id, string lang, int? revision, ContentLinkClick click,
            HttpRequest request, ContentLinkClicks service, CancellationToken ct) =>
        {
            if (Page(kind, id, lang, revision) is not { } page || kind == "post" && click.ReplyId.HasValue)
                return Results.BadRequest();
            if (request.Headers["Sec-Fetch-Site"] is { Count: > 0 } site && site != "same-origin")
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            return await service.RecordAsync(page, click, ct) is long count ? Results.Ok(count) : Results.NotFound();
        }).RequireRateLimiting(Writes).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(32768));
    }

    private static ContentLinkPage? Page(string kind, Guid id, string lang, int? revision) =>
        kind is "topic" or "post" && id != Guid.Empty && PostLanguages.ManualChoice(lang) is { } language &&
        (revision is null || kind == "post" && revision > 0)
            ? new(kind, id, language, revision)
            : null;
}
