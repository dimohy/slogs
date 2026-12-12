using System.Globalization;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;

namespace Slogs.Data;

public static class ChatEndpoints
{
    private const string ChatWrites = "chat-writes";
    private const string ChatConnections = "chat-connections";
    private const string ChatPresenceWrites = "chat-presence-writes";
    private const long MaxRequestBytes = EditorImageStorage.MaxImageBytes + 16 * 1024;

    public static void AddChatLimits(this IServiceCollection services) => services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy(ChatWrites, context => RateLimitPartition.GetSlidingWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 24, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0
            }));
        options.AddConcurrencyLimiter(ChatConnections, limiter =>
        {
            limiter.PermitLimit = 256;
            limiter.QueueLimit = 0;
        });
        options.AddPolicy(ChatPresenceWrites, context => RateLimitPartition.GetSlidingWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 120, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0
            }));
    });

    public static void MapChat(this IEndpointRouteBuilder app)
    {
        var chat = app.MapGroup("/api/chat");
        chat.MapGet("/translations", async (long[] id, string? lang, HttpContext context, ChatService service, ContentLanguage language, CancellationToken cancellation) =>
        {
            if (id.Length is 0 or > ChatService.HistoryLength) return Results.BadRequest();
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(await service.TranslationsAsync(id, language.For(lang), cancellation), ChatJson.Default.ChatTranslationArray);
        });
        chat.MapGet("/state", async (long? seen, HttpContext context, ChatService service, CancellationToken cancellation) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(await service.ReadAsync(seen, cancellation), ChatJson.Default.ChatState);
        });
        chat.MapGet("/events", StreamAsync).RequireRateLimiting(ChatConnections);
        chat.MapPut("/presence/{id:guid}", async (Guid id, long? revision, HttpContext context, ChatService service, ChatPresence presence) =>
        {
            if (!IsSameOrigin(context.Request)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (id == Guid.Empty || revision is <= 0) return Results.BadRequest();
            var actor = await service.GetActorAsync(context);
            if (revision is long sequence)
            {
                if (!presence.UpdateStream(id, sequence, actor.Key)) return Results.StatusCode(StatusCodes.Status410Gone);
            }
            else presence.Renew(id, actor.Key);
            return Results.NoContent();
        }).RequireRateLimiting(ChatPresenceWrites);
        chat.MapDelete("/presence/{id:guid}", (Guid id, long? revision, HttpContext context, ChatPresence presence) =>
        {
            if (!IsSameOrigin(context.Request)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (id == Guid.Empty || revision is <= 0) return Results.BadRequest();
            if (revision is long sequence) presence.UpdateStream(id, sequence, null);
            else presence.Leave(id);
            return Results.NoContent();
        }).RequireRateLimiting(ChatPresenceWrites);
        chat.MapPost("/session", async (HttpContext context, ChatService service) =>
        {
            if (!IsSameOrigin(context.Request)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            context.Response.Headers.CacheControl = "no-store";
            var actor = await service.GetActorAsync(context);
            return Results.Json(new ChatSession(actor.DisplayName, actor.UserName), ChatJson.Default.ChatSession);
        }).RequireRateLimiting(ChatWrites);
        chat.MapPost("/messages", SendAsync).RequireRateLimiting(ChatWrites);
        chat.MapGet("/images/{id:long}", async (long id, HttpContext context, ChatService service, CancellationToken cancellation) =>
        {
            var image = await service.ReadImageAsync(id, cancellation);
            if (image is null) return Results.NotFound();
            context.Response.Headers.CacheControl = "public, max-age=3600";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.Bytes(image.Bytes, image.ContentType);
        });
    }

    private static async Task<IResult> SendAsync(HttpContext context, ChatService service, CancellationToken cancellation)
    {
        var request = context.Request;
        if (!IsSameOrigin(request)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!request.HasFormContentType) return Error("메시지 형식을 확인해 주세요.");
        if (request.ContentLength > MaxRequestBytes) return Error("이미지는 5MB 이하만 보낼 수 있습니다.", 413);
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxRequestBytes;

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = EditorImageStorage.MaxImageBytes,
                ValueCountLimit = 4,
                ValueLengthLimit = ChatService.MaxTextLength * 4
            }, cancellation);
        }
        catch (InvalidDataException)
        {
            return Error("메시지 또는 이미지 크기를 확인해 주세요.");
        }

        var text = form["text"].ToString().Trim();
        if (!Guid.TryParse(form["clientId"].ToString(), out var clientId) || clientId == Guid.Empty || form.Files.Count > 1)
        {
            return Error("메시지 형식을 확인해 주세요.");
        }

        var file = form.Files.GetFile("image");
        if (text.Length > ChatService.MaxTextLength || text.Contains('\0') || (text.Length == 0 && file is null))
        {
            return Error("메시지는 2,000자 이내로 입력하거나 이미지를 첨부해 주세요.");
        }

        ValidatedEditorImage? image = null;
        if (file is not null)
        {
            try
            {
                await using var stream = file.OpenReadStream();
                image = await EditorImageStorage.ValidateAsync(stream, file.FileName, file.ContentType, file.Length, cancellation);
            }
            catch (InvalidOperationException error)
            {
                return Error(error.Message);
            }
        }

        var actor = await service.GetActorAsync(context);
        var result = await service.SendAsync(actor, clientId, text, image, cancellation);
        return Results.Json(result, ChatJson.Default.ChatMessage);
    }

    private static async Task StreamAsync(long? after, bool? trackPresence, HttpContext context, ChatService service, ChatUpdates updates,
        ChatPresence presence, CancellationToken cancellation)
    {
        var cursor = Math.Max(0, after ?? 0);
        if (long.TryParse(context.Request.Headers["Last-Event-ID"], NumberStyles.None, CultureInfo.InvariantCulture, out var resumed))
        {
            cursor = Math.Max(cursor, resumed);
        }

        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache, no-transform";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        if (trackPresence == true)
        {
            var streamId = presence.OpenStream();
            using var disconnected = cancellation.Register(() => presence.CloseStream(streamId));
            try
            {
                await response.WriteAsync($"event: presence-session\ndata: {streamId:D}\n\n", cancellation);
                await WriteEventsAsync(cursor, response, service, updates, presence, cancellation);
            }
            finally
            {
                presence.CloseStream(streamId);
            }
            return;
        }
        await WriteEventsAsync(cursor, response, service, updates, presence, cancellation);
    }

    private static async Task WriteEventsAsync(long cursor, HttpResponse response, ChatService service, ChatUpdates updates,
        ChatPresence presence, CancellationToken cancellation)
    {
        await response.WriteAsync(": connected\n\n", cancellation);
        await response.Body.FlushAsync(cancellation);
        long? lastMessageVersion = null;
        var lastCount = -1;
        while (!cancellation.IsCancellationRequested)
        {
            var update = updates.Observe();
            var count = presence.Count();
            if (count != lastCount)
            {
                lastCount = count;
                await response.WriteAsync($"event: presence\ndata: {lastCount.ToString(CultureInfo.InvariantCulture)}\n\n", cancellation);
                await response.Body.FlushAsync(cancellation);
            }

            if (lastMessageVersion != update.MessageVersion)
            {
                var messages = await service.AfterAsync(cursor, cancellation);
                foreach (var message in messages)
                {
                    cursor = message.Id;
                    var json = JsonSerializer.Serialize(message, ChatJson.Default.ChatMessage);
                    await response.WriteAsync($"id: {cursor.ToString(CultureInfo.InvariantCulture)}\ndata: {json}\n\n", cancellation);
                    await response.Body.FlushAsync(cancellation);
                }

                if (messages.Length == ChatService.HistoryLength) continue;
                lastMessageVersion = update.MessageVersion;
            }

            try
            {
                await update.Changed.WaitAsync(TimeSpan.FromSeconds(10), cancellation);
            }
            catch (TimeoutException)
            {
                await response.WriteAsync(": heartbeat\n\n", cancellation);
                await response.Body.FlushAsync(cancellation);
            }
        }
    }

    private static bool IsSameOrigin(HttpRequest request) => string.Equals(request.Headers.Origin.ToString(),
        $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase);

    private static IResult Error(string message, int statusCode = 400) =>
        Results.Json(new ApiErrorResponse(message), ChatJson.Default.ApiErrorResponse, statusCode: statusCode);
}
