using System.ComponentModel;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Slogs.Data;

[McpServerToolType]
public sealed class SlogsTranslationMcpTools(
    IHttpContextAccessor context,
    IDbContextFactory<SlogsDbContext> logFactory,
    IDbContextFactory<ForumDbContext> forumFactory)
{
    [McpServerTool(Name = "slogs_group_public_translations")]
    [Description("Group the authenticated author's existing public posts or forum topics as one publication. English is the public fallback. The other IDs remain as editable source translations, and their former public URLs redirect to the English item's canonical URL. Use only after the owner authorizes grouping.")]
    public async Task<string> GroupAsync(
        [Description("Use log or forum.")] string kind,
        [Description("GUID of the public English item. Its ID and engagement are retained.")] Guid englishId,
        [Description("GUID of the public Korean variant, if registered.")] Guid? koreanId = null,
        [Description("GUID of the public Japanese variant, if registered.")] Guid? japaneseId = null,
        [Description("GUID of the public Simplified Chinese variant, if registered.")] Guid? chineseId = null,
        [Description("Optional neutral public slug for a log. The prior English slug remains as a redirect.")] string? canonicalSlug = null,
        CancellationToken cancellationToken = default)
    {
        var actor = RequirePersonalAccount();

        var editions = new[] { (koreanId, "ko"), (japaneseId, "ja"), (chineseId, "zh-Hans") }
            .Where(edition => edition.Item1.HasValue).ToArray();
        var distinctIds = editions.Select(edition => edition.Item1!.Value).Append(englishId).ToHashSet();
        if (editions.Length == 0 || distinctIds.Count != editions.Length + 1 || distinctIds.Contains(Guid.Empty))
        {
            throw new McpException("영어 원문과 번역은 서로 다른 공개 글이어야 합니다.");
        }

        var variants = editions.ToDictionary(edition => edition.Item1!.Value, edition => edition.Item2);
        return kind switch
        {
            "log" => await GroupLogsAsync(actor.UserName, englishId, variants, canonicalSlug, cancellationToken),
            "forum" when canonicalSlug is null => await GroupForumAsync(actor.UserName, englishId, variants, cancellationToken),
            _ => throw new McpException("글 종류는 log 또는 forum입니다. 주소 이름은 log에서만 지정할 수 있습니다.")
        };
    }

    [McpServerTool(Name = "slogs_add_public_translations")]
    [Description("Add missing translations to an existing public Slogs log or forum topic owned by the authenticated author. The original text, URL, comments and existing translations are preserved. A request is atomic and can safely be retried unchanged. Use only when the user authorizes making the translations public.")]
    public async Task<string> AddAsync(
        [Description("Use log or forum.")] string kind,
        [Description("ID of the canonical public item from its public API response.")] Guid originalId,
        [Description("Original content language: ko, en, zh-Hans or ja. Specify it explicitly for legacy posts.")] string originalLanguage,
        [Description("Current original title, exactly as returned by the public API.")] string originalTitle,
        [Description("SHA-256 of the exact UTF-8 original Markdown returned by the public API, in hex.")] string originalBodySha256,
        [Description("JSON array of missing translations. Each has language, title and markdown. Logs also accept a translated summary.")] string editionsJson,
        CancellationToken cancellationToken)
    {
        var actor = RequirePersonalAccount();
        var original = PostLanguages.ManualChoice(originalLanguage);
        if (kind is not ("log" or "forum") || originalId == Guid.Empty || original is null)
        {
            throw new McpException("글 종류와 공개 글 ID, 원문 언어를 확인해 주세요.");
        }

        var editions = ReadEditions(editionsJson, original, kind == "forum");
        return kind == "forum"
            ? await AddForumAsync(actor.UserName, originalId, original, originalTitle, originalBodySha256, editions, cancellationToken)
            : await AddLogsAsync(actor.UserName, originalId, original, originalTitle, originalBodySha256, editions, cancellationToken);
    }

    private AuthUser RequirePersonalAccount()
    {
        var principal = context.HttpContext?.User;
        return principal?.Identity?.AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme &&
            SlogsAuthentication.TryCreateUser(principal) is { } user
            ? user : throw new McpException("Slogs 개인 계정으로 연결해 주세요.");
    }

    private async Task<string> AddLogsAsync(string author, Guid id, string language, string title, string hash,
        Edition[] editions, CancellationToken cancellationToken)
    {
        await using var db = await logFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var root = await db.Posts.Include(post => post.Translations)
            .SingleOrDefaultAsync(post => post.Id == id && post.TranslationOfId == null && !post.IsDraft && post.Author == author, cancellationToken)
            ?? throw new McpException("로그인한 계정이 작성한 공개 슬로그를 찾지 못했습니다.");
        RequireCurrentSource(root.Language, root.Title, root.Body, language, title, hash);
        root.Language = language;
        foreach (var edition in editions)
        {
            var current = root.Translations.SingleOrDefault(post => post.Language == edition.Language);
            var summary = edition.Summary ?? (edition.Markdown.Length <= 140 ? edition.Markdown : edition.Markdown[..140] + "…");
            if (current is not null)
            {
                RequireMatchingEdition(!current.IsDraft && current.Title == edition.Title && current.Body == edition.Markdown && current.Summary == summary);
                continue;
            }

            db.Posts.Add(new PostRecord
            {
                TranslationOfId = id, Language = edition.Language, Author = root.Author,
                Slug = $"translation-{id:N}-{edition.Language.ToLowerInvariant()}",
                Title = edition.Title, Body = edition.Markdown, Summary = summary, ThumbnailUrl = root.ThumbnailUrl,
                PublishedAt = root.PublishedAt, UpdatedAt = root.UpdatedAt, TagsJson = root.TagsJson, SeriesJson = root.SeriesJson,
                ReadTimeMinutes = Math.Max(1, (int)Math.Ceiling(edition.Markdown.Length / 250.0))
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return SlogsSite.SpaceOrigin + SlogsSite.LogPath(root.Author, root.Slug);
    }

    private async Task<string> AddForumAsync(string author, Guid id, string language, string title, string hash,
        Edition[] editions, CancellationToken cancellationToken)
    {
        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var root = await db.Topics.Include(topic => topic.Translations)
            .SingleOrDefaultAsync(topic => topic.Id == id && topic.TranslationOfId == null && !topic.Hidden && topic.Author == author, cancellationToken)
            ?? throw new McpException("로그인한 계정이 작성한 공개 포럼 글을 찾지 못했습니다.");
        RequireCurrentSource(root.Language, root.Title, root.Body, language, title, hash);
        root.Language = language;
        foreach (var edition in editions)
        {
            var current = root.Translations.SingleOrDefault(topic => topic.Language == edition.Language);
            if (current is not null)
            {
                RequireMatchingEdition(!current.Hidden && current.Title == edition.Title && current.Body == edition.Markdown);
                continue;
            }

            db.Topics.Add(new ForumTopicRecord
            {
                Id = Guid.NewGuid(), TranslationOfId = id, Language = edition.Language,
                Author = root.Author, Board = root.Board, Title = edition.Title, Body = edition.Markdown,
                CreatedAt = root.CreatedAt, LastActivity = root.LastActivity, RelatedPostId = root.RelatedPostId
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return SlogsSite.ForumOrigin + ForumBoards.TopicPath(id);
    }

    private static Edition[] ReadEditions(string json, string originalLanguage, bool forum)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Array && document.RootElement.GetArrayLength() is >= 1 and <= 3)
            {
                var editions = new List<Edition>();
                var languages = new HashSet<string>(StringComparer.Ordinal) { originalLanguage };
                foreach (var element in document.RootElement.EnumerateArray())
                {
                    var language = PostLanguages.ManualChoice(element.GetProperty("language").GetString());
                    var title = element.GetProperty("title").GetString()?.Trim();
                    var markdown = element.GetProperty("markdown").GetString();
                    var summary = element.TryGetProperty("summary", out var value) ? value.GetString()?.Trim() : null;
                    if (language is null || !languages.Add(language) || string.IsNullOrWhiteSpace(title)
                        || title.Length > (forum ? 160 : 200) || string.IsNullOrWhiteSpace(markdown)
                        || (forum && markdown.Length > 20_000) || summary?.Length > 500)
                    {
                        throw new McpException("번역 언어의 중복과 제목·본문·요약의 길이를 확인해 주세요.");
                    }

                    editions.Add(new Edition(language, title, markdown, summary));
                }

                return editions.ToArray();
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new McpException("번역 배열에는 언어, 제목, 마크다운 본문이 필요합니다.");
        }

        throw new McpException("빠진 언어 번역을 한 편에서 세 편까지 보내 주세요.");
    }

    private static void RequireCurrentSource(string? currentLanguage, string currentTitle, string currentBody,
        string language, string title, string hash)
    {
        if ((currentLanguage is not null && currentLanguage != language) || currentTitle != title ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(currentBody))), hash, StringComparison.OrdinalIgnoreCase))
        {
            throw new McpException("원문이 달라졌습니다. 제목과 본문을 다시 확인해 주세요.");
        }
    }

    private static void RequireMatchingEdition(bool matches)
    {
        if (!matches) throw new McpException("해당 언어의 기존 번역이 있습니다. 기존 번역을 덮어쓰지 않았습니다.");
    }

    private sealed record Edition(string Language, string Title, string Markdown, string? Summary);

    private async Task<string> GroupLogsAsync(string author, Guid mainId, Dictionary<Guid, string> variants,
        string? requestedSlug, CancellationToken cancellationToken)
    {
        await using var db = await logFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var ids = variants.Keys.Append(mainId).ToArray();
        var items = await db.Posts.Where(post => ids.Contains(post.Id) && post.Author == author && !post.IsDraft)
            .ToDictionaryAsync(post => post.Id, cancellationToken);
        RequireComplete(ids, items.Count);
        var main = items[mainId];
        RequireCompatible(main.TranslationOfId, main.Language, null, ContentLanguage.Default);
        if (requestedSlug is { } slug && slug != main.Slug)
        {
            if (main.PreviousSlug is not null || slug.Length is < 1 or > 220 ||
                !slug.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') ||
                await db.Posts.AnyAsync(post => post.Slug == slug || post.PreviousSlug == slug, cancellationToken))
            {
                throw new McpException("사용할 수 없는 슬로그 주소입니다.");
            }

            main.PreviousSlug = main.Slug;
            main.Slug = slug;
        }

        main.Language = ContentLanguage.Default;
        foreach (var (id, language) in variants)
        {
            var translated = items[id];
            RequireCompatible(translated.TranslationOfId, translated.Language, mainId, language);
            if (translated.TranslationOfId is null)
            {
                var comments = await db.Comments.Where(comment => comment.PostId == id).ToListAsync(cancellationToken);
                foreach (var comment in comments) comment.PostId = mainId;
                main.ViewCount += translated.ViewCount;
                main.LikedByJson = MergeUsers(main.LikedByJson, translated.LikedByJson);
                main.BookmarkedByJson = MergeUsers(main.BookmarkedByJson, translated.BookmarkedByJson);
            }

            translated.TranslationOfId = mainId;
            translated.Language = language;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return SlogsSite.SpaceOrigin + SlogsSite.LogPath(main.Author, main.Slug);
    }

    private async Task<string> GroupForumAsync(string author, Guid mainId, Dictionary<Guid, string> variants,
        CancellationToken cancellationToken)
    {
        await using var db = await forumFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var ids = variants.Keys.Append(mainId).ToArray();
        var items = await db.Topics.Where(topic => ids.Contains(topic.Id) && topic.Author == author && !topic.Hidden)
            .ToDictionaryAsync(topic => topic.Id, cancellationToken);
        RequireComplete(ids, items.Count);
        var main = items[mainId];
        RequireCompatible(main.TranslationOfId, main.Language, null, ContentLanguage.Default);
        main.Language = ContentLanguage.Default;
        foreach (var (id, language) in variants)
        {
            var translated = items[id];
            RequireCompatible(translated.TranslationOfId, translated.Language, mainId, language);
            if (translated.Board != main.Board || translated.Pinned || translated.AcceptedReplyId.HasValue)
            {
                throw new McpException("같은 게시판에서 고정이나 채택 상태가 없는 글을 번역으로 묶을 수 있습니다.");
            }

            var replies = await db.Replies.Where(reply => reply.TopicId == id).ToListAsync(cancellationToken);
            foreach (var reply in replies) reply.TopicId = mainId;
            if (translated.TranslationOfId is null) main.ViewCount += translated.ViewCount;
            if (translated.LastActivity > main.LastActivity) main.LastActivity = translated.LastActivity;
            translated.TranslationOfId = mainId;
            translated.Language = language;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return SlogsSite.ForumOrigin + ForumBoards.TopicPath(mainId);
    }

    private static void RequireComplete(Guid[] ids, int count)
    {
        if (ids.Length != count) throw new McpException("로그인한 계정이 작성한 공개 글만 묶을 수 있습니다.");
    }

    private static void RequireCompatible(Guid? oldMain, string? oldLanguage, Guid? requestedMain, string language)
    {
        if (oldLanguage is not null && (oldMain != requestedMain || oldLanguage != language))
        {
            throw new McpException("이미 다른 글이나 언어로 등록된 번역입니다.");
        }
    }

    private static string MergeUsers(string primary, string translated) => JsonSerializer.Serialize(
        JsonSerializer.Deserialize(primary, SlogsJsonSerializerContext.Default.StringArray)!
            .Union(JsonSerializer.Deserialize(translated, SlogsJsonSerializerContext.Default.StringArray)!, StringComparer.OrdinalIgnoreCase)
            .ToArray(), SlogsJsonSerializerContext.Default.StringArray);
}
