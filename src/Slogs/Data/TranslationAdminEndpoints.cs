using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Slogs.Data;

public static class TranslationAdminEndpoints
{
    public static void MapTranslationAdmin(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/translations");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var cookie = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (!cookie.Succeeded || SlogsAuthentication.TryCreateUser(cookie.Principal) is not { IsAdmin: true })
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!HttpMethods.IsGet(http.Request.Method) && http.Request.Headers.Origin.ToString() != $"{http.Request.Scheme}://{http.Request.Host}")
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            return await next(context);
        });
        group.MapGet("", async (IDbContextFactory<SlogsDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var state = await db.Database.SqlQueryRaw<TranslationAdminState>("""
                SELECT enabled AS "Enabled",chat_model AS "ChatModel",publication_model AS "PublicationModel",version AS "Version",models AS "Models",
                    (SELECT count(*) FROM slogs_translation_queue WHERE kind='chat') AS "ChatQueued",
                    (SELECT count(*) FROM slogs_translation_queue WHERE kind<>'chat') AS "ContentQueued",
                    (SELECT count(*) FROM slogs_translation_queue WHERE attempts>0) AS "Failed"
                FROM slogs_translation_settings
                """).SingleAsync(ct);
            return Results.Json(state, SlogsJsonSerializerContext.Default.TranslationAdminState);
        });
        group.MapPut("", async (TranslationSettings request, IDbContextFactory<SlogsDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var changed = await db.Database.ExecuteSqlAsync($"""
                UPDATE slogs_translation_settings SET enabled={request.Enabled},chat_model={request.ChatModel},
                    publication_model={request.PublicationModel},version=version+1 WHERE version={request.Version}
                    AND ({request.ChatModel}=ANY(models) OR {request.ChatModel}=chat_model)
                    AND ({request.PublicationModel}=ANY(models) OR {request.PublicationModel}=publication_model)
                """,ct);
            return changed == 1 ? Results.NoContent() : Results.Conflict();
        });
    }
}
