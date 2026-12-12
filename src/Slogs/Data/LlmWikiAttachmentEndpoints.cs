namespace Slogs.Data;

public static class LlmWikiAttachmentEndpoints
{
    public static RouteGroupBuilder MapLlmWikiAttachments(this RouteGroupBuilder api)
    {
        api.MapGet("/llm-wiki/entries/{entryId:guid}/attachments", async (
            HttpContext context, LlmWikiService service, Guid entryId, CancellationToken ct) =>
        {
            var user = SlogsAuthentication.TryCreateUser(context.User);
            if (user is null) return Results.Unauthorized();
            context.Response.Headers.CacheControl = "no-store";
            var files = await service.ListAttachmentsAsync(user.UserName, entryId, ct);
            return files is null ? Results.NotFound() : Results.Ok(files);
        });
        api.MapPost("/llm-wiki/entries/{entryId:guid}/attachments", async (
            HttpContext context, LlmWikiService service, Guid entryId, LlmWikiAttachmentUploadRequest request, CancellationToken ct) =>
        {
            var user = SlogsAuthentication.TryCreateUser(context.User);
            if (user is null) return Results.Unauthorized();
            try
            {
                var file = await service.AddAttachmentAsync(user.UserName, entryId, request, ct);
                return file is null ? Results.NotFound() : Results.Created($"/api/llm-wiki/entries/{entryId}/attachments/{file.Id}", file);
            }
            catch (InvalidOperationException ex) { return Results.BadRequest(new ApiErrorResponse(ex.Message)); }
        });
        api.MapGet("/llm-wiki/entries/{entryId:guid}/attachments/{attachmentId:guid}", async (
            HttpContext context, LlmWikiService service, Guid entryId, Guid attachmentId, CancellationToken ct) =>
        {
            var user = SlogsAuthentication.TryCreateUser(context.User);
            if (user is null) return Results.Unauthorized();
            var file = await service.GetAttachmentAsync(user.UserName, entryId, attachmentId, ct);
            if (file is null) return Results.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.File(file.Content, file.ContentType, file.FileName, enableRangeProcessing: false);
        });
        api.MapDelete("/llm-wiki/entries/{entryId:guid}/attachments/{attachmentId:guid}", async (
            HttpContext context, LlmWikiService service, Guid entryId, Guid attachmentId, CancellationToken ct) =>
        {
            var user = SlogsAuthentication.TryCreateUser(context.User);
            if (user is null) return Results.Unauthorized();
            return await service.DeleteAttachmentAsync(user.UserName, entryId, attachmentId, ct) ? Results.NoContent() : Results.NotFound();
        });

        return api;
    }
}
