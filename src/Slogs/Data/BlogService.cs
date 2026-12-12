using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.EntityFrameworkCore;

namespace Slogs.Data;

public sealed class BlogService(
    IDbContextFactory<SlogsDbContext> dbFactory,
    PostImageService postImageService,
    ContentLanguage contentLanguage)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static IQueryable<PostRecord> PublicSitemapPosts(SlogsDbContext db)
        => db.Posts.AsNoTracking().Where(post => !post.IsDraft && post.TranslationOfId == null);

    public async Task<int> CountPublicSitemapPostsAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await PublicSitemapPosts(db).CountAsync(cancellationToken);
    }

    public async Task<SitemapEntry[]> GetPublicSitemapEntriesAsync(int skip, int count, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var posts = await PublicSitemapPosts(db).OrderBy(post => post.PublishedAt).ThenBy(post => post.Id)
            .Skip(skip).Take(count)
            .Select(post => new { post.Author, post.Slug, post.UpdatedAt, post.Language, Translations = post.Translations
                .Where(row => !row.IsDraft && post.Language != null).Select(row => row.Language).ToArray() })
            .ToArrayAsync(cancellationToken);
        return posts.SelectMany(post => SeoMetadata.PublicEditionEntries(
            new(SlogsSite.LogPath(post.Author, post.Slug), post.UpdatedAt, Priority: 0.9m),
            PostLanguages.Registered(post.Language ?? PostLanguages.Korean, post.Translations))).ToArray();
    }

    public async Task<IReadOnlyList<BlogPost>> GetLatestAsync(int count)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var records = await db.Posts
            .AsNoTracking()
            .Include(x => x.Comments)
            .Where(x => !x.IsDraft && x.TranslationOfId == null)
            .OrderByDescending(x => x.PublishedAt)
            .Take(count)
            .ToListAsync();

        return await LocalizedPostsAsync(db, records);
    }

    public async Task<IReadOnlyList<BlogPost>> SearchPostsAsync(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return await GetLatestAsync(15);
        }

        var lowered = query.Trim().ToLowerInvariant();
        var hashed = lowered.TrimStart('#');
        var bySeries = lowered.StartsWith("#", StringComparison.Ordinal) ? hashed : lowered;

        var posts = await LoadPostModelsAsync();
        var filtered = posts
            .Where(p =>
                p.Title.Contains(lowered, StringComparison.OrdinalIgnoreCase)
                || p.Summary.Contains(lowered, StringComparison.OrdinalIgnoreCase)
                || p.Body.Contains(lowered, StringComparison.OrdinalIgnoreCase)
                || p.Author.Contains(lowered, StringComparison.OrdinalIgnoreCase)
                || p.Tags.Any(t => t.Contains(lowered, StringComparison.OrdinalIgnoreCase))
                || p.Tags.Any(t => t.Equals(hashed, StringComparison.OrdinalIgnoreCase))
                || p.Series.Any(t => t.Contains(bySeries, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.PublishedAt)
            .ToList();

        return filtered;
    }

    public async Task<BlogPost?> GetBySlugAsync(string slug, string? viewerUserName = null, bool localize = false, string? language = null)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var record = await FindPostBySlugAsync(db, slug, tracking: false, includeComments: true);
        if (localize && record?.TranslationOfId is Guid parentId && !record.IsDraft)
        {
            record = await db.Posts.AsNoTracking().Include(post => post.Comments).SingleAsync(post => post.Id == parentId);
        }
        if (record is null || !CanViewPost(record, viewerUserName))
        {
            return null;
        }

        if (localize && !record.IsDraft)
        {
            return await LocalizedPostAsync(db, record, language);
        }

        var model = ToModel(record);
        if (!record.IsDraft && record.Language is not null && model.IsAuthor(viewerUserName ?? ""))
        {
            var rootId = record.TranslationOfId ?? record.Id;
            var editions = await db.Posts.AsNoTracking()
                .Where(edition => !edition.IsDraft && edition.Author == record.Author && edition.Language != null
                    && (edition.Id == rootId || edition.TranslationOfId == rootId))
                .Select(edition => new { edition.Id, edition.Slug, edition.Language })
                .ToArrayAsync();
            model.CanonicalSlug = editions.Single(edition => edition.Id == rootId).Slug;
            model.EditableTranslations = editions.ToDictionary(edition => edition.Language!, edition => edition.Slug);
        }

        return model;
    }

    public async Task<BlogPost?> GetBySlugForReadAsync(string slug, string? viewerUserName = null, string? language = null)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var record = await FindPostBySlugAsync(db, slug, tracking: true, includeComments: true);
        if (record?.TranslationOfId is Guid parentId && !record.IsDraft)
        {
            record = await db.Posts.Include(post => post.Comments).SingleAsync(post => post.Id == parentId);
        }
        if (record is null || !CanViewPost(record, viewerUserName))
        {
            return null;
        }

        if (!record.IsDraft)
        {
            record.ViewCount += 1;
            await db.SaveChangesAsync();
        }

        return record.IsDraft ? ToModel(record) : await LocalizedPostAsync(db, record, language);
    }

    public async Task<BlogPost?> UpdatePostAsync(string slug, string userName, string title, string summary, string body, string tags, string? series, string? thumbnailUrl = null, bool? isDraft = null, string? newSlug = null)
    {
        var user = NormalizeUser(userName);
        if (string.IsNullOrWhiteSpace(user))
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var post = await FindPostBySlugAsync(db, slug, tracking: true, includeComments: true, includeRevisions: true);
        if (post is null || !post.Author.Equals(user, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var (finalTitle, finalSummary, finalBody) = PrepareContent(title, summary, body, isDraft ?? post.IsDraft);
        var parsedTags = ParseTags(tags).Take(5).ToList();
        var parsedSeries = ParseSeries(series);
        var now = DateTime.UtcNow;

        if (!post.IsDraft)
        {
            if (isDraft == true)
            {
                return null;
            }

            EnsureBaselineRevision(db, post);
            ApplyPostContent(post, finalTitle, finalSummary, finalBody, parsedTags, parsedSeries, thumbnailUrl, now);
            var nextRevisionNumber = post.Revisions.Select(x => x.RevisionNumber).DefaultIfEmpty(0).Max() + 1;
            db.PostRevisions.Add(CreateRevisionRecord(post, nextRevisionNumber, now));
            await db.SaveChangesAsync();
            await postImageService.SyncPostImagesAsync(user, post.Id, finalBody, post.ThumbnailUrl);
            return ToModel(post);
        }

        if (!string.IsNullOrWhiteSpace(newSlug))
        {
            var slugs = await GetReservedSlugsAsync(db.Posts.AsNoTracking().Where(x => x.Id != post.Id));
            post.Slug = CreateUniqueSlug(newSlug, slugs);
        }

        ApplyPostContent(post, finalTitle, finalSummary, finalBody, parsedTags, parsedSeries, thumbnailUrl, now);
        if (isDraft.HasValue && !isDraft.Value)
        {
            post.IsDraft = false;
            post.PublishedAt = now;
            var nextRevisionNumber = post.Revisions.Select(x => x.RevisionNumber).DefaultIfEmpty(0).Max() + 1;
            db.PostRevisions.Add(CreateRevisionRecord(post, nextRevisionNumber, now));
        }

        await db.SaveChangesAsync();
        await postImageService.SyncPostImagesAsync(user, post.Id, finalBody, post.ThumbnailUrl);
        return ToModel(post);
    }

    public async Task<bool> DeletePostAsync(string slug, string userName)
    {
        var user = NormalizeUser(userName);
        if (string.IsNullOrWhiteSpace(user))
        {
            return false;
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var post = await FindPostBySlugAsync(db, slug, tracking: true, includeComments: true);
        if (post is null || !post.Author.Equals(user, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        await postImageService.DeletePostImagesAsync(user, post.Id, post.Body);
        db.Posts.Remove(post);
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<IReadOnlyList<BlogPost>> GetRelatedPostsAsync(string slug, int maxCount)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return Array.Empty<BlogPost>();
        }

        var posts = await LoadPostModelsAsync(includeComments: false);
        var source = posts.FirstOrDefault(x => x.Slug.Equals(slug.Trim(), StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            return Array.Empty<BlogPost>();
        }

        var sourceTags = source.Tags.Select(t => t.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var sourceSeries = source.Series.Select(s => s.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

        return posts
            .Where(p => !p.Slug.Equals(source.Slug, StringComparison.OrdinalIgnoreCase))
            .Select(p =>
            {
                var score = 0;
                score += p.Tags.Count(t => sourceTags.Contains(t.ToLowerInvariant())) * 3;
                score += p.Series.Count(s => sourceSeries.Contains(s.ToLowerInvariant())) * 2;
                if (p.Author.Equals(source.Author, StringComparison.OrdinalIgnoreCase))
                {
                    score += 1;
                }

                return (Post: p, Score: score);
            })
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Post.PublishedAt)
            .ThenBy(x => x.Post.Title, StringComparer.OrdinalIgnoreCase)
            .Take(maxCount)
            .Select(x => x.Post)
            .ToList();
    }

    public async Task<(BlogPost? Previous, BlogPost? Next)> GetAdjacentPostsAsync(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return (null, null);
        }

        var ordered = (await LoadPostModelsAsync(includeComments: false))
            .OrderByDescending(x => x.PublishedAt)
            .ThenBy(x => x.Slug, StringComparer.Ordinal)
            .ToArray();

        var index = Array.FindIndex(ordered, x => x.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return (null, null);
        }

        var previous = index + 1 < ordered.Length ? ordered[index + 1] : null;
        var next = index - 1 >= 0 ? ordered[index - 1] : null;
        return (previous, next);
    }

    public async Task<IReadOnlyList<PostRevisionSummaryResponse>> GetPostRevisionsAsync(string slug, string? viewerUserName = null)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return Array.Empty<PostRevisionSummaryResponse>();
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var record = await FindPostBySlugAsync(db, slug, tracking: false, includeComments: false);
        if (record is null || !CanViewPost(record, viewerUserName) || record.IsDraft)
        {
            return Array.Empty<PostRevisionSummaryResponse>();
        }

        var revisions = await db.PostRevisions
            .AsNoTracking()
            .Where(x => x.PostId == record.Id)
            .OrderBy(x => x.RevisionNumber)
            .ToListAsync();
        if (revisions.Count == 0)
        {
            revisions.Add(CreateRevisionRecord(record, 1, record.PublishedAt));
        }

        var result = new List<PostRevisionSummaryResponse>();
        PostRevisionRecord? previous = null;
        foreach (var revision in revisions)
        {
            result.Add(ToRevisionSummaryResponse(revision, previous));
            previous = revision;
        }

        return result;
    }

    public async Task<PostRevisionResponse?> GetPostRevisionAsync(string slug, int revisionNumber, string? viewerUserName = null)
    {
        if (string.IsNullOrWhiteSpace(slug) || revisionNumber <= 0)
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var record = await FindPostBySlugAsync(db, slug, tracking: false, includeComments: false);
        if (record is null || !CanViewPost(record, viewerUserName) || record.IsDraft)
        {
            return null;
        }

        var revisions = await db.PostRevisions
            .AsNoTracking()
            .Where(x => x.PostId == record.Id)
            .OrderBy(x => x.RevisionNumber)
            .ToListAsync();
        if (revisions.Count == 0)
        {
            revisions.Add(CreateRevisionRecord(record, 1, record.PublishedAt));
        }

        var revisionIndex = revisions.FindIndex(x => x.RevisionNumber == revisionNumber);
        if (revisionIndex < 0)
        {
            return null;
        }

        var previous = revisionIndex > 0 ? revisions[revisionIndex - 1] : null;
        return ToRevisionResponse(revisions[revisionIndex], previous);
    }

    public async Task<IReadOnlyList<BlogPost>> GetByTagAsync(string tag)
    {
        var normalized = tag.Trim().ToLowerInvariant();
        var posts = await LoadPostModelsAsync();
        return posts
            .Where(p => p.Tags.Any(t => t.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.PublishedAt)
            .ToList();
    }

    public async Task<IReadOnlyList<BlogPost>> GetByAuthorAsync(string author)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var normalized = NormalizeUser(author);
        var records = await db.Posts
            .AsNoTracking()
            .Include(x => x.Comments)
            .Where(p => p.Author == normalized)
            .Where(p => !p.IsDraft && p.TranslationOfId == null)
            .OrderByDescending(x => x.PublishedAt)
            .ToListAsync();

        return await LocalizedPostsAsync(db, records);
    }

    public async Task<IReadOnlyList<BlogPost>> GetManageByAuthorAsync(string author)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var normalized = NormalizeUser(author);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Array.Empty<BlogPost>();
        }

        var records = await db.Posts
            .AsNoTracking()
            .Include(x => x.Comments)
            .Where(p => p.Author == normalized)
            .OrderByDescending(x => x.UpdatedAt)
            .ThenByDescending(x => x.PublishedAt)
            .ToListAsync();

        return records.Select(ToModel).ToList();
    }

    public async Task<IReadOnlyList<BlogPost>> GetByAuthorsAsync(IEnumerable<string> authors)
    {
        var normalizedAuthors = authors
            .Select(NormalizeUser)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (normalizedAuthors.Count == 0)
        {
            return Array.Empty<BlogPost>();
        }

        var posts = await LoadPostModelsAsync();
        return posts
            .Where(p => normalizedAuthors.Contains(p.Author))
            .OrderByDescending(x => x.PublishedAt)
            .ToList();
    }

    public async Task<IReadOnlyList<string>> GetTrendingTagsAsync(int topCount)
    {
        var posts = await LoadPostModelsAsync(includeComments: false);
        return posts
            .SelectMany(p => p.Tags)
            .GroupBy(t => t.ToLowerInvariant())
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key)
            .Take(topCount)
            .Select(g => g.Key)
            .ToList();
    }

    public async Task<IReadOnlyList<(string Tag, int Count)>> GetTagCloudAsync(int topCount)
    {
        var posts = await LoadPostModelsAsync(includeComments: false);
        return posts
            .SelectMany(p => p.Tags)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .GroupBy(t => t.Trim())
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(topCount)
            .Select(g => (Tag: g.Key, Count: g.Count()))
            .ToList();
    }

    public async Task<IReadOnlyList<(string Author, int Count)>> GetAuthorCloudAsync(int topCount)
    {
        var posts = await LoadPostModelsAsync(includeComments: false);
        return posts
            .GroupBy(p => p.Author.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => !string.IsNullOrWhiteSpace(g.Key))
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(topCount)
            .Select(g => (Author: g.Key, Count: g.Count()))
            .ToList();
    }

    public async Task<IReadOnlyList<(string Series, int Count)>> GetSeriesCloudAsync(int topCount)
    {
        var posts = await LoadPostModelsAsync(includeComments: false);
        return posts
            .SelectMany(p => p.Series)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .GroupBy(s => s.Trim())
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(topCount)
            .Select(g => (Series: g.Key, Count: g.Count()))
            .ToList();
    }

    public async Task<IReadOnlyList<(string Series, int Count, int LikeCount)>> GetPopularSeriesAsync(int topCount)
    {
        var posts = await LoadPostModelsAsync(includeComments: false);
        return BuildSeriesSummaries(posts)
            .OrderByDescending(x => x.LikeCount)
            .ThenByDescending(x => x.Count)
            .ThenBy(x => x.Series, StringComparer.OrdinalIgnoreCase)
            .Take(topCount)
            .ToList();
    }

    public async Task<IReadOnlyList<(string Series, int Count, int LikeCount)>> GetSeriesByAuthorAsync(string author, int topCount)
    {
        var normalizedAuthor = NormalizeUser(author);
        if (string.IsNullOrWhiteSpace(normalizedAuthor))
        {
            return Array.Empty<(string Series, int Count, int LikeCount)>();
        }

        var posts = await LoadPostModelsAsync(includeComments: false);
        return BuildSeriesSummaries(posts.Where(x => x.Author.Equals(normalizedAuthor, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.Count)
            .ThenByDescending(x => x.LikeCount)
            .ThenBy(x => x.Series, StringComparer.OrdinalIgnoreCase)
            .Take(topCount)
            .ToList();
    }

    public async Task<IReadOnlyList<string>> GetSeriesAsync(int topCount)
    {
        var posts = await LoadPostModelsAsync(includeComments: false);
        return posts
            .SelectMany(p => p.Series)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .GroupBy(x => x.Trim())
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(topCount)
            .Select(g => g.Key)
            .ToList();
    }

    public async Task<IReadOnlyList<BlogPost>> GetBySeriesAsync(string series)
    {
        var normalized = series.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Array.Empty<BlogPost>();
        }

        var posts = await LoadPostModelsAsync();
        return posts
            .Where(p => p.Series.Any(x => x.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.PublishedAt)
            .ToList();
    }

    public IReadOnlyList<string> ParseTagsForDisplay(string tags)
    {
        return ParseTags(tags).ToList();
    }

    public async Task<BlogPost> CreatePostAsync(string title, string author, string summary, string body, string tags, string? series, string? thumbnailUrl = null, bool isDraft = false, string? slug = null)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var finalAuthor = string.IsNullOrWhiteSpace(author) ? "guest" : NormalizeUser(author);
        var (finalTitle, finalSummary, finalBody) = PrepareContent(title, summary, body, isDraft);
        var parsedTags = ParseTags(tags).Take(5).ToList();
        var parsedSeries = ParseSeries(series);
        var now = DateTime.UtcNow;

        var slugs = await GetReservedSlugsAsync(db.Posts.AsNoTracking());
        var newPost = new PostRecord
        {
            Title = finalTitle,
            Author = finalAuthor,
            Summary = finalSummary,
            ThumbnailUrl = ResolveRepresentativeImageUrl(thumbnailUrl, finalBody),
            Body = finalBody,
            PublishedAt = now,
            UpdatedAt = now,
            IsDraft = isDraft,
            Slug = CreateUniqueSlug(string.IsNullOrWhiteSpace(slug) ? finalTitle : slug, slugs),
            ReadTimeMinutes = Math.Max(1, (int)Math.Ceiling(finalBody.Length / 250.0)),
            TagsJson = ToJson(parsedTags),
            SeriesJson = ToJson(parsedSeries)
        };

        db.Posts.Add(newPost);
        if (!isDraft)
        {
            db.PostRevisions.Add(CreateRevisionRecord(newPost, 1, now));
        }

        await db.SaveChangesAsync();
        await postImageService.SyncPostImagesAsync(finalAuthor, newPost.Id, finalBody, newPost.ThumbnailUrl);
        return ToModel(newPost);
    }

    public async Task<bool> ToggleLikeAsync(string slug, string userName)
    {
        var normalizedUser = NormalizeUser(userName);
        if (string.IsNullOrWhiteSpace(normalizedUser))
        {
            return false;
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var post = await FindPostBySlugAsync(db, slug, tracking: true, includeComments: false);
        if (post is null || post.IsDraft)
        {
            return false;
        }

        var likedBy = DeserializeSet(post.LikedByJson);
        var shouldAdd = likedBy.Add(normalizedUser);
        if (!shouldAdd)
        {
            _ = likedBy.Remove(normalizedUser);
        }

        post.LikedByJson = ToJson(likedBy);
        await db.SaveChangesAsync();
        return likedBy.Contains(normalizedUser);
    }

    public async Task<bool> ToggleBookmarkAsync(string slug, string userName)
    {
        var normalizedUser = NormalizeUser(userName);
        if (string.IsNullOrWhiteSpace(normalizedUser))
        {
            return false;
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var post = await FindPostBySlugAsync(db, slug, tracking: true, includeComments: false);
        if (post is null || post.IsDraft)
        {
            return false;
        }

        var bookmarkedBy = DeserializeSet(post.BookmarkedByJson);
        var shouldAdd = bookmarkedBy.Add(normalizedUser);
        if (!shouldAdd)
        {
            _ = bookmarkedBy.Remove(normalizedUser);
        }

        post.BookmarkedByJson = ToJson(bookmarkedBy);
        await db.SaveChangesAsync();
        return bookmarkedBy.Contains(normalizedUser);
    }

    public async Task<IReadOnlyList<BlogPost>> GetLikedPostsAsync(string userName)
    {
        var normalizedUser = NormalizeUser(userName);
        if (string.IsNullOrWhiteSpace(normalizedUser))
        {
            return Array.Empty<BlogPost>();
        }

        var posts = await LoadPostModelsAsync();
        return posts
            .Where(p => p.IsLikedBy(normalizedUser))
            .OrderByDescending(x => x.PublishedAt)
            .ToList();
    }

    public Task<BlogComment?> AddCommentAsync(string slug, string author, string content)
    {
        return AddCommentAsync(slug, author, string.Empty, content, null);
    }

    public Task<BlogComment?> AddCommentAsync(string slug, string userName, string displayName, string content)
    {
        return AddCommentAsync(slug, userName, displayName, content, null);
    }

    public async Task<BlogComment?> AddCommentAsync(string slug, string userName, string displayName, string content, Guid? parentCommentId)
    {
        var normalizedUser = NormalizeUser(userName);
        if (string.IsNullOrWhiteSpace(normalizedUser) || string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var post = await FindPostBySlugAsync(db, slug, tracking: true, includeComments: true);
        if (post is null || post.IsDraft)
        {
            return null;
        }

        if (parentCommentId.HasValue && !post.Comments.Any(comment => comment.Id == parentCommentId.Value))
        {
            return null;
        }

        var now = DateTime.UtcNow;
        var comment = new CommentRecord
        {
            PostId = post.Id,
            Author = string.IsNullOrWhiteSpace(displayName) ? userName.Trim() : displayName.Trim(),
            AuthorNormalized = normalizedUser,
            Content = content.Trim(),
            CreatedAt = now,
            UpdatedAt = now,
            ParentCommentId = parentCommentId
        };

        db.Comments.Add(comment);
        await db.SaveChangesAsync();
        return ToModel(comment);
    }

    public async Task<bool> RemoveCommentAsync(string slug, Guid commentId, string userName, bool isAdmin = false)
    {
        var normalizedUser = NormalizeUser(userName);
        if (string.IsNullOrWhiteSpace(normalizedUser))
        {
            return false;
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var post = await FindPostBySlugAsync(db, slug, tracking: true, includeComments: true);
        if (post is null)
        {
            return false;
        }

        var comment = post.Comments.FirstOrDefault(c => c.Id == commentId);
        if (comment is null || !CanDeleteComment(comment, normalizedUser, isAdmin))
        {
            return false;
        }

        var idsToDelete = new HashSet<Guid> { comment.Id };
        var queue = new Queue<Guid>(idsToDelete);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            var childComments = post.Comments.Where(x => x.ParentCommentId == id).ToList();
            foreach (var child in childComments)
            {
                if (idsToDelete.Add(child.Id))
                {
                    queue.Enqueue(child.Id);
                }
            }
        }

        db.Comments.RemoveRange(post.Comments.Where(c => idsToDelete.Contains(c.Id)));
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> UpdateCommentAsync(string slug, Guid commentId, string userName, string content, bool isAdmin = false)
    {
        var normalizedUser = NormalizeUser(userName);
        if (string.IsNullOrWhiteSpace(normalizedUser) || string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        var post = await FindPostBySlugAsync(db, slug, tracking: true, includeComments: true);
        if (post is null)
        {
            return false;
        }

        var comment = post.Comments.FirstOrDefault(c => c.Id == commentId);
        if (comment is null || !CanDeleteComment(comment, normalizedUser, isAdmin))
        {
            return false;
        }

        var normalizedContent = content.Trim();
        if (normalizedContent.Length > 1000)
        {
            return false;
        }

        comment.Content = normalizedContent;
        comment.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<IReadOnlyList<BlogPost>> GetBookmarkedPostsAsync(string userName)
    {
        var normalizedUser = NormalizeUser(userName);
        if (string.IsNullOrWhiteSpace(normalizedUser))
        {
            return Array.Empty<BlogPost>();
        }

        var posts = await LoadPostModelsAsync();
        return posts
            .Where(p => p.IsBookmarkedBy(normalizedUser))
            .OrderByDescending(x => x.PublishedAt)
            .ToList();
    }

    private async Task<List<BlogPost>> LoadPostModelsAsync(bool includeComments = true, bool publishedOnly = true)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        IQueryable<PostRecord> query = db.Posts.AsNoTracking();
        if (publishedOnly)
        {
            query = query.Where(x => !x.IsDraft && x.TranslationOfId == null);
        }

        if (includeComments)
        {
            query = query.Include(x => x.Comments);
        }

        var records = await query.ToListAsync();
        return publishedOnly ? await LocalizedPostsAsync(db, records) : records.Select(ToModel).ToList();
    }

    private static async Task<List<string>> GetReservedSlugsAsync(IQueryable<PostRecord> posts)
    {
        var rows = await posts.Select(post => new { post.Slug, post.PreviousSlug }).ToListAsync();
        return rows.Select(row => row.Slug).Concat(rows.Select(row => row.PreviousSlug).OfType<string>()).ToList();
    }

    private static Task<PostRecord?> FindPostBySlugAsync(
        SlogsDbContext db,
        string slug,
        bool tracking,
        bool includeComments,
        bool includeRevisions = false)
    {
        var normalizedSlug = slug.Trim().ToLowerInvariant();
        IQueryable<PostRecord> query = tracking ? db.Posts : db.Posts.AsNoTracking();
        if (includeComments)
        {
            query = query.Include(x => x.Comments);
        }

        if (includeRevisions)
        {
            query = query.Include(x => x.Revisions);
        }

        return query.FirstOrDefaultAsync(x => x.Slug == normalizedSlug || x.PreviousSlug == normalizedSlug);
    }

    private async Task<BlogPost> LocalizedPostAsync(SlogsDbContext db, PostRecord record, string? manualLanguage)
    {
        var original = record.Language ?? PostLanguages.Korean;
        var translations = record.Language is null ? [] : await db.Posts.AsNoTracking()
            .Where(post => !post.IsDraft && post.TranslationOfId == record.Id).ToArrayAsync();
        var preferred = contentLanguage.For(manualLanguage);
        var selected = translations.FirstOrDefault(post => post.Language == preferred) ?? record;
        var reading = ToModel(record, selected, preferred);
        reading.Language = selected.Language ?? original;
        reading.AvailableLanguages = PostLanguages.Registered(original, translations.Select(post => post.Language));
        return reading;
    }

    private async Task<List<BlogPost>> LocalizedPostsAsync(SlogsDbContext db, IReadOnlyList<PostRecord> records)
    {
        var language = contentLanguage.Current;
        var ids = records.Where(record => record.Language is not null && record.Language != language).Select(record => record.Id).ToArray();
        if (ids.Length == 0)
        {
            return records.Select(ToModel).ToList();
        }

        var translations = await db.Posts.AsNoTracking()
            .Where(post => !post.IsDraft && post.Language == language && post.TranslationOfId.HasValue
                && ids.Contains(post.TranslationOfId.Value))
            .ToDictionaryAsync(post => post.TranslationOfId!.Value);
        return records.Select(record => translations.TryGetValue(record.Id, out var translation)
            ? ToModel(record, translation) : ToModel(record)).ToList();
    }

    private static bool CanDeleteComment(CommentRecord comment, string normalizedUser, bool isAdmin)
    {
        return isAdmin
            || string.Equals(
                string.IsNullOrWhiteSpace(comment.AuthorNormalized)
                    ? NormalizeUser(comment.Author)
                    : comment.AuthorNormalized,
                normalizedUser,
                StringComparison.OrdinalIgnoreCase);
    }

    private static BlogPost ToModel(PostRecord record) => ToModel(record, record);

    private static BlogPost ToModel(PostRecord record, PostRecord text, string? commentLanguage = null)
    {
        return new BlogPost
        {
            Id = record.Id,
            Title = text.Title,
            Language = text.Language,
            Slug = record.Slug,
            Author = record.Author,
            Summary = text.Summary,
            ThumbnailUrl = text.ThumbnailUrl,
            Body = text.Body,
            PublishedAt = record.PublishedAt,
            UpdatedAt = record.UpdatedAt,
            IsDraft = record.IsDraft,
            ReadTimeMinutes = text.ReadTimeMinutes,
            ViewCount = record.ViewCount,
            DisplayLabels = record.Id == text.Id ? [] : DeserializeList(record.TagsJson).Zip(DeserializeList(text.TagsJson))
                .Concat(DeserializeList(record.SeriesJson).Zip(DeserializeList(text.SeriesJson)))
                .GroupBy(pair => pair.First).ToDictionary(group => group.Key, group => group.First().Second),
            Tags = DeserializeList(record.TagsJson),
            Series = DeserializeList(record.SeriesJson),
            LikedBy = DeserializeSet(record.LikedByJson),
            BookmarkedBy = DeserializeSet(record.BookmarkedByJson),
            Comments = record.Comments
                .OrderByDescending(x => x.CreatedAt)
                .Select(comment => ToModel(comment, commentLanguage))
                .ToList()
        };
    }

    private static PostRevisionSummaryResponse ToRevisionSummaryResponse(PostRevisionRecord record, PostRevisionRecord? previous)
    {
        return new PostRevisionSummaryResponse(
            record.RevisionNumber,
            record.CreatedAt,
            GetChangedFields(record, previous));
    }

    private static PostRevisionResponse ToRevisionResponse(PostRevisionRecord record, PostRevisionRecord? previous)
    {
        return new PostRevisionResponse(
            record.RevisionNumber,
            record.CreatedAt,
            record.Title,
            record.Summary,
            record.Body,
            DeserializeList(record.TagsJson),
            DeserializeList(record.SeriesJson),
            record.ThumbnailUrl,
            GetChangedFields(record, previous),
            GetRevisionDiffs(record, previous));
    }

    private static IReadOnlyList<string> GetChangedFields(PostRevisionRecord current, PostRevisionRecord? previous)
    {
        if (previous is null)
        {
            return ["첫 공개"];
        }

        var changed = new List<string>();
        if (!string.Equals(current.Title, previous.Title, StringComparison.Ordinal))
        {
            changed.Add("제목");
        }

        if (!string.Equals(current.Summary, previous.Summary, StringComparison.Ordinal))
        {
            changed.Add("요약");
        }

        if (!string.Equals(current.Body, previous.Body, StringComparison.Ordinal))
        {
            changed.Add("본문");
        }

        if (!string.Equals(current.TagsJson, previous.TagsJson, StringComparison.Ordinal))
        {
            changed.Add("태그");
        }

        if (!string.Equals(current.SeriesJson, previous.SeriesJson, StringComparison.Ordinal))
        {
            changed.Add("시리즈");
        }

        if (!string.Equals(current.ThumbnailUrl, previous.ThumbnailUrl, StringComparison.Ordinal))
        {
            changed.Add("대표 이미지");
        }

        return changed.Count == 0 ? ["변경 없음"] : changed;
    }

    private static IReadOnlyList<PostRevisionFieldDiff> GetRevisionDiffs(PostRevisionRecord current, PostRevisionRecord? previous)
    {
        var diffs = new List<PostRevisionFieldDiff>();
        AddRevisionDiff(diffs, "title", "제목", previous?.Title ?? string.Empty, current.Title, previous is null);
        AddRevisionDiff(diffs, "summary", "요약", previous?.Summary ?? string.Empty, current.Summary, previous is null);
        AddRevisionDiff(diffs, "body", "본문", previous?.Body ?? string.Empty, current.Body, previous is null);
        AddRevisionDiff(
            diffs,
            "tags",
            "태그",
            previous is null ? string.Empty : FormatRevisionList(previous.TagsJson, "#"),
            FormatRevisionList(current.TagsJson, "#"),
            previous is null);
        AddRevisionDiff(
            diffs,
            "series",
            "시리즈",
            previous is null ? string.Empty : FormatRevisionList(previous.SeriesJson, string.Empty),
            FormatRevisionList(current.SeriesJson, string.Empty),
            previous is null);
        AddRevisionDiff(diffs, "thumbnail", "대표 이미지", previous?.ThumbnailUrl ?? string.Empty, current.ThumbnailUrl, previous is null);
        return diffs;
    }

    private static void AddRevisionDiff(
        List<PostRevisionFieldDiff> diffs,
        string field,
        string label,
        string previousValue,
        string currentValue,
        bool includeInitialValue)
    {
        if (string.Equals(previousValue, currentValue, StringComparison.Ordinal))
        {
            return;
        }

        if (includeInitialValue && string.IsNullOrWhiteSpace(currentValue))
        {
            return;
        }

        diffs.Add(new PostRevisionFieldDiff(field, label, CreateLineDiff(previousValue, currentValue)));
    }

    private static IReadOnlyList<PostRevisionDiffLine> CreateLineDiff(string previousValue, string currentValue)
    {
        var previousLines = SplitRevisionText(previousValue);
        var currentLines = SplitRevisionText(currentValue);
        var table = new int[previousLines.Length + 1, currentLines.Length + 1];

        for (var i = previousLines.Length - 1; i >= 0; i--)
        {
            for (var j = currentLines.Length - 1; j >= 0; j--)
            {
                table[i, j] = string.Equals(previousLines[i], currentLines[j], StringComparison.Ordinal)
                    ? table[i + 1, j + 1] + 1
                    : Math.Max(table[i + 1, j], table[i, j + 1]);
            }
        }

        var lines = new List<PostRevisionDiffLine>();
        var previousIndex = 0;
        var currentIndex = 0;
        while (previousIndex < previousLines.Length && currentIndex < currentLines.Length)
        {
            if (string.Equals(previousLines[previousIndex], currentLines[currentIndex], StringComparison.Ordinal))
            {
                lines.Add(new PostRevisionDiffLine("unchanged", previousLines[previousIndex]));
                previousIndex++;
                currentIndex++;
            }
            else if (table[previousIndex + 1, currentIndex] >= table[previousIndex, currentIndex + 1])
            {
                lines.Add(new PostRevisionDiffLine("removed", previousLines[previousIndex]));
                previousIndex++;
            }
            else
            {
                lines.Add(new PostRevisionDiffLine("added", currentLines[currentIndex]));
                currentIndex++;
            }
        }

        while (previousIndex < previousLines.Length)
        {
            lines.Add(new PostRevisionDiffLine("removed", previousLines[previousIndex]));
            previousIndex++;
        }

        while (currentIndex < currentLines.Length)
        {
            lines.Add(new PostRevisionDiffLine("added", currentLines[currentIndex]));
            currentIndex++;
        }

        return lines;
    }

    private static string[] SplitRevisionText(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        return value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
    }

    private static string FormatRevisionList(string json, string prefix)
    {
        var values = DeserializeList(json);
        return values.Count == 0 ? string.Empty : string.Join(", ", values.Select(x => $"{prefix}{x}"));
    }

    private (string Title, string Summary, string Body) PrepareContent(string? title, string? summary, string? body, bool isDraft)
    {
        title = title?.Trim() ?? string.Empty;
        summary = summary?.Trim() ?? string.Empty;
        body = body?.Trim() ?? string.Empty;
        // Keep empty draft fields editable. Translated hints belong to the reader's UI.
        if (isDraft) return (title, summary, body);

        var ui = new UiText(contentLanguage.Current);
        if (title.Length == 0) title = ui["제목 없음"];
        if (body.Length == 0) body = ui["내용이 없습니다."];
        if (summary.Length == 0) summary = body.Length > 140 ? body[..140] + "..." : body;
        return (title, summary, body);
    }

    private static void ApplyPostContent(
        PostRecord post,
        string title,
        string summary,
        string body,
        IReadOnlyList<string> tags,
        IReadOnlyList<string> series,
        string? thumbnailUrl,
        DateTime updatedAt)
    {
        post.Title = title;
        post.Summary = summary;
        post.ThumbnailUrl = ResolveRepresentativeImageUrl(thumbnailUrl, body);
        post.Body = body;
        post.TagsJson = ToJson(tags);
        post.SeriesJson = ToJson(series);
        post.UpdatedAt = updatedAt;
        post.ReadTimeMinutes = Math.Max(1, (int)Math.Ceiling(body.Length / 250.0));
    }

    private static void EnsureBaselineRevision(SlogsDbContext db, PostRecord post)
    {
        if (post.Revisions.Count > 0)
        {
            return;
        }

        var baseline = CreateRevisionRecord(post, 1, post.PublishedAt);
        db.PostRevisions.Add(baseline);
        post.Revisions.Add(baseline);
    }

    private static PostRevisionRecord CreateRevisionRecord(PostRecord post, int revisionNumber, DateTime createdAt)
        => new()
        {
            PostId = post.Id,
            RevisionNumber = revisionNumber,
            Title = post.Title,
            Summary = post.Summary,
            ThumbnailUrl = post.ThumbnailUrl,
            Body = post.Body,
            TagsJson = post.TagsJson,
            SeriesJson = post.SeriesJson,
            CreatedAt = createdAt,
            Author = post.Author
        };

    private static BlogComment ToModel(CommentRecord record, string? language = null)
    {
        return new BlogComment
        {
            Id = record.Id,
            Author = record.Author,
            AuthorNormalized = record.AuthorNormalized,
            Content = record.Content,
            TranslatedContent = language is null ? null : ContentLanguage.Translation(record.EditionsJson, language),
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            ParentCommentId = record.ParentCommentId
        };
    }

    private static IEnumerable<string> ParseTags(string tags)
    {
        return tags
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.TrimStart('#').ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> ParseSeries(string? series)
    {
        if (string.IsNullOrWhiteSpace(series))
        {
            return [];
        }

        return [series.Trim()];
    }

    private static IReadOnlyList<(string Series, int Count, int LikeCount)> BuildSeriesSummaries(IEnumerable<BlogPost> posts)
    {
        return posts
            .SelectMany(post => post.Series
                .Where(series => !string.IsNullOrWhiteSpace(series))
                .Select(series => (Series: series.Trim(), LikeCount: post.LikeCount)))
            .GroupBy(x => x.Series, StringComparer.OrdinalIgnoreCase)
            .Select(group => (
                Series: group.Key,
                Count: group.Count(),
                LikeCount: group.Sum(x => x.LikeCount)))
            .ToList();
    }

    private static string NormalizeOptionalUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        if (trimmed.StartsWith("/", StringComparison.Ordinal) && !trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return trimmed.Length <= 500 ? trimmed : trimmed[..500];
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? (trimmed.Length <= 500 ? trimmed : trimmed[..500])
            : string.Empty;
    }

    private static string ResolveRepresentativeImageUrl(string? explicitUrl, string body)
    {
        var normalizedUrl = NormalizeOptionalUrl(explicitUrl);
        if (!string.IsNullOrWhiteSpace(normalizedUrl))
        {
            return normalizedUrl;
        }

        return NormalizeOptionalUrl(MarkdownRenderer.FindFirstImage(body)?.Url);
    }

    private static string CreateUniqueSlug(string value, IReadOnlyCollection<string> existingSlugs)
    {
        var baseSlug = SlugGenerator.Normalize(value);
        var slug = baseSlug;
        var index = 2;

        while (existingSlugs.Any(p => p.Equals(slug, StringComparison.OrdinalIgnoreCase)))
        {
            var suffix = $"-{index}";
            var safeBaseSlug = baseSlug.Length + suffix.Length > SlugGenerator.MaxLength
                ? baseSlug[..(SlugGenerator.MaxLength - suffix.Length)].Trim('-')
                : baseSlug;
            slug = SlugGenerator.Normalize($"{safeBaseSlug}{suffix}");
            index++;
        }

        return slug;
    }

    internal static List<string> DeserializeList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize(json, GetJsonTypeInfo<List<string>>()) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static HashSet<string> DeserializeSet(string? json)
    {
        return DeserializeList(json)
            .Select(NormalizeUser)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string ToJson(IEnumerable<string> values)
    {
        var normalizedValues = values
            .Select(x => x.Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return JsonSerializer.Serialize(normalizedValues, GetJsonTypeInfo<string[]>());
    }

    private static JsonTypeInfo<T> GetJsonTypeInfo<T>()
    {
        return (JsonTypeInfo<T>?)SlogsJsonSerializerContext.Default.GetTypeInfo(typeof(T))
            ?? throw new InvalidOperationException($"JSON metadata for {typeof(T).FullName} is not registered.");
    }

    private static string NormalizeUser(string value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    private static bool CanViewPost(PostRecord post, string? viewerUserName)
        => !post.IsDraft
            || post.Author.Equals(NormalizeUser(viewerUserName ?? string.Empty), StringComparison.OrdinalIgnoreCase);
}
