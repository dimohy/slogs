using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace Slogs.Data;

public sealed class ChatService(IDbContextFactory<ChatDbContext> factory, ChatUpdates updates)
{
    public const int MaxTextLength = 2000;
    public const int HistoryLength = 50;
    private static readonly TimeSpan GuestLifetime = TimeSpan.FromDays(180);
    private static readonly Expression<Func<StoredChatMessage, ChatMessage>> Message = message =>
        new(message.Id, message.DisplayName, message.UserName, message.Text, message.SentAt, message.ImageContentType != null);

    public async Task<ChatActor> GetActorAsync(HttpContext context)
    {
        if (context.User.Identity?.AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme &&
            SlogsAuthentication.TryCreateUser(context.User) is { } user)
        {
            var name = string.IsNullOrWhiteSpace(user.DisplayName) ? user.UserName : user.DisplayName;
            return new("user:" + user.UserName, name, user.UserName);
        }

        var cancellation = context.RequestAborted;
        var isPublicHost = SlogsSite.IsForumHost(context.Request.Host.Host) || SlogsSite.IsSpaceHost(context.Request.Host.Host);
        var cookieName = isPublicHost ? "__Secure-slogs.chat.guest" : "slogs.chat.guest";
        await using var db = await factory.CreateDbContextAsync(cancellation);
        ChatGuest? guest = null;
        if (Guid.TryParseExact(context.Request.Cookies[cookieName], "N", out var token))
        {
            guest = await db.Guests.AsNoTracking().SingleOrDefaultAsync(item => item.Token == token, cancellation);
        }

        if (guest is null)
        {
            guest = new() { Token = Guid.NewGuid() };
            db.Guests.Add(guest);
            await db.SaveChangesAsync(cancellation);
        }

        context.Response.Cookies.Append(cookieName, guest.Token.ToString("N"), new CookieOptions
        {
            Domain = isPublicHost ? SlogsSite.ForumHost : null,
            Path = "/api/chat",
            Secure = isPublicHost || context.Request.IsHttps,
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            MaxAge = GuestLifetime
        });

        var number = guest.Id.ToString(CultureInfo.InvariantCulture);
        return new("guest:" + number, "손님#" + number, null);
    }

    public async Task<ChatState> ReadAsync(long? seen, CancellationToken cancellation)
    {
        await using var db = await factory.CreateDbContextAsync(cancellation);
        var recent = await db.Messages.AsNoTracking().OrderByDescending(item => item.Id)
            .Take(HistoryLength).Select(Message).ToArrayAsync(cancellation);
        var cursor = recent.FirstOrDefault()?.Id ?? 0;
        var unread = seen is null ? recent.LongLength : seen >= 0 && seen < cursor
            ? await db.Messages.LongCountAsync(item => item.Id > seen && item.Id <= cursor, cancellation) : 0;
        Array.Reverse(recent);
        return new(recent, cursor, unread);
    }

    public async Task<ChatMessage[]> AfterAsync(long cursor, CancellationToken cancellation)
    {
        await using var db = await factory.CreateDbContextAsync(cancellation);
        return await db.Messages.AsNoTracking().Where(item => item.Id > cursor)
            .OrderBy(item => item.Id).Take(HistoryLength).Select(Message).ToArrayAsync(cancellation);
    }

    public async Task<ChatTranslation[]> TranslationsAsync(long[] ids, string language, CancellationToken cancellation)
    {
        await using var db = await factory.CreateDbContextAsync(cancellation);
        return await db.Database.SqlQuery<ChatTranslation>($"""
            SELECT m."Id", m."EditionsJson"::jsonb ->> {language} AS "Text",
                EXISTS (SELECT 1 FROM slogs_translation_queue q WHERE q.kind='chat' AND q.source_id=m."Id"::text) AS "Pending"
            FROM "ChatMessages" m WHERE m."Id" = ANY({ids})
            """).ToArrayAsync(cancellation);
    }

    public async Task<ChatMessage> SendAsync(ChatActor actor, Guid clientId, string text, ValidatedEditorImage? image, CancellationToken cancellation)
    {
        await using var db = await factory.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        // Allocation and commit order must agree so a reader never skips an ID that commits late.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(2937765427230419608)", cancellation);
        var existing = await db.Messages.AsNoTracking().Where(item => item.ActorKey == actor.Key && item.ClientId == clientId)
            .Select(Message).SingleOrDefaultAsync(cancellation);
        if (existing is not null) return existing;

        var now = DateTime.UtcNow;
        var stored = new StoredChatMessage
        {
            ActorKey = actor.Key, ClientId = clientId, DisplayName = actor.DisplayName, UserName = actor.UserName,
            Text = text, SentAt = now.AddTicks(-(now.Ticks % 10)), ImageBytes = image?.Bytes, ImageContentType = image?.ContentType
        };
        db.Messages.Add(stored);
        await db.SaveChangesAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        updates.Publish();
        return new(stored.Id, stored.DisplayName, stored.UserName, stored.Text, stored.SentAt, stored.ImageContentType is not null);
    }

    public async Task<ChatImage?> ReadImageAsync(long id, CancellationToken cancellation)
    {
        await using var db = await factory.CreateDbContextAsync(cancellation);
        return await db.Messages.AsNoTracking().Where(item => item.Id == id && item.ImageContentType != null)
            .Select(item => new ChatImage(item.ImageBytes!, item.ImageContentType!)).SingleOrDefaultAsync(cancellation);
    }
}

public sealed class ChatUpdates
{
    private readonly object sync = new();
    private TaskCompletionSource changed = NewSignal();
    private long messageVersion;

    public (long MessageVersion, Task Changed) Observe()
    {
        lock (sync)
            return (messageVersion, changed.Task);
    }

    public void Publish() => Notify(messageAdded: true);

    public void PublishPresence() => Notify(messageAdded: false);

    private void Notify(bool messageAdded)
    {
        lock (sync)
        {
            if (messageAdded) messageVersion++;
            var previous = changed;
            changed = NewSignal();
            previous.SetResult();
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed record ChatActor(string Key, string DisplayName, string? UserName);
public sealed record ChatSession(string DisplayName, string? UserName);
public sealed record ChatMessage(long Id, string DisplayName, string? UserName, string Text, DateTime SentAt, bool HasImage);
public sealed record ChatState(ChatMessage[] Messages, long Cursor, long Unread);
public sealed record ChatTranslation(long Id, string? Text, bool Pending);
public sealed record ChatImage(byte[] Bytes, string ContentType);

[JsonSerializable(typeof(ChatState))]
[JsonSerializable(typeof(ChatTranslation[]))]
[JsonSerializable(typeof(ChatSession))]
[JsonSerializable(typeof(ChatMessage))]
[JsonSerializable(typeof(ApiErrorResponse))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal partial class ChatJson : JsonSerializerContext;
