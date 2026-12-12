using Microsoft.AspNetCore.Authentication.Cookies;

namespace Slogs.Data;

public static class ForumEndpoints
{
    public static void MapForum(this IEndpointRouteBuilder app)
    {
        var forum = app.MapGroup("/api/forum");
        forum.MapGet("/topics", (ForumService service, string? board, string? q, bool? newest, int? page, CancellationToken ct)
            => service.ListAsync(board, q is { Length: > 180 } ? q[..180] : q, newest == true, page ?? 1, ct));
        forum.MapGet("/topics/{id:guid}", async (Guid id, bool? localize, string? lang, ForumService service, CancellationToken ct)
            => await service.TopicAsync(id, ct, localize != false, lang) is { } topic ? Results.Ok(topic) : Results.NotFound());
        forum.MapGet("/logs/{id:guid}/topics", (Guid id, string? lang, ForumService service, CancellationToken ct)
            => service.RelatedTopicsAsync(id, ct, lang));
        forum.MapPost("/topics/{id:guid}/view", async (Guid id, ForumService service, CancellationToken ct)
            => await service.RecordViewAsync(id, ct) is { } view ? Results.Ok(view) : Results.NotFound());

        var member = forum.MapGroup("").RequireAuthorization();
        member.MapGet("/inbox", (ForumService service, CancellationToken ct) => service.InboxAsync(ct));
        member.MapGet("/reports", async (HttpContext context, ForumService service, CancellationToken ct)
            => SlogsAuthentication.TryCreateUser(context.User)?.IsAdmin == true
                ? Results.Ok(await service.ReportsAsync(ct)) : Results.Forbid());

        member.MapPost("/topics", (ForumCreateRequest request, HttpContext context, ForumService service)
            => Execute(context, user => service.CreateAsync(request, user, context.RequestAborted)));
        member.MapPost("/topics/{id:guid}/edit", (Guid id, ForumEditRequest request, HttpContext context, ForumService service)
            => IsPersonalAccount(context)
                ? Execute(context, user => service.EditAsync(id, request, user, context.RequestAborted))
                : Task.FromResult(Results.Forbid()));
        member.MapPost("/images", UploadImageAsync);
        member.MapPost("/topics/{id:guid}/replies", (Guid id, ForumReplyRequest request, HttpContext context, ForumService service)
            => Execute(context, user => service.ReplyAsync(id, request, user, context.RequestAborted)));
        member.MapPost("/topics/{id:guid}/answer", (Guid id, ForumAcceptRequest request, HttpContext context, ForumService service)
            => Execute(context, user => service.AcceptAsync(id, request, user, context.RequestAborted)));
        member.MapPost("/topics/{id:guid}/moderate", (Guid id, ForumModerationRequest request, HttpContext context, ForumService service)
            => Execute(context, user => service.ModerateAsync(id, request, user, context.RequestAborted)));
        member.MapPost("/topics/{id:guid}/report", (Guid id, ForumReportRequest request, HttpContext context, ForumService service)
            => Execute(context, user => service.ReportAsync(id, request, user, context.RequestAborted)));
        member.MapPost("/reports/{id:guid}/resolve", (Guid id, HttpContext context, ForumService service)
            => Execute(context, user => service.ResolveReportAsync(id, user, context.RequestAborted)));
    }

    private static async Task<IResult> Execute(HttpContext context, Func<AuthUser, Task<ForumWriteResult>> command)
    {
        if (SlogsAuthentication.TryCreateUser(context.User) is not { } user)
        {
            return Results.Unauthorized();
        }

        var result = await command(user);
        var status = result.Error switch
        {
            null => StatusCodes.Status200OK,
            "forbidden" => StatusCodes.Status403Forbidden,
            "missing" => StatusCodes.Status404NotFound,
            "closed" or "editConflict" => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest
        };
        return Results.Json(result, SlogsJsonSerializerContext.Default.ForumWriteResult, statusCode: status);
    }

    private static async Task<IResult> UploadImageAsync(HttpContext context, EditorImageStorage storage)
    {
        if (!IsPersonalAccount(context) || SlogsAuthentication.TryCreateUser(context.User) is null)
        {
            return Results.Unauthorized();
        }

        if (!context.Request.HasFormContentType ||
            (await context.Request.ReadFormAsync(context.RequestAborted)).Files.GetFile("image") is not { } image)
        {
            return Results.BadRequest(new ApiErrorResponse("첨부할 이미지 파일을 찾을 수 없습니다."));
        }

        try
        {
            await using var source = image.OpenReadStream();
            return Results.Ok(await storage.SaveForumAsync(source, image.FileName, image.ContentType,
                image.Length, context.RequestAborted));
        }
        catch (InvalidOperationException error)
        {
            return Results.BadRequest(new ApiErrorResponse(error.Message));
        }
    }

    private static bool IsPersonalAccount(HttpContext context) =>
        context.User.Identity?.AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme;
}
