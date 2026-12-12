namespace Slogs.Data;

public sealed class ServerSlogsApiBackend(
    BlogService blogService,
    AuthService authService,
    LlmWikiService llmWikiService,
    SlogsMcpPolicyPromptService mcpPolicyPromptService,
    SkillRegistryService skillRegistryService,
    ObsidianVaultService obsidianVaultService,
    ObsidianStorageQuotaService obsidianStorageQuotaService,
    IHttpContextAccessor httpContextAccessor) : ISlogsApiBackend
{
    public Task<AuthUser?> GetCurrentUserAsync()
        => Task.FromResult(GetCurrentUser());

    public Task<AuthUser> UpdateProfileAsync(string userName, ProfileUpdateRequest request)
        => authService.UpdateProfileAsync(
            ResolveUserName(userName),
            request.DisplayName,
            request.Email,
            request.ProfileImageUrl,
            request.Bio);

    public Task<IReadOnlyList<BlogPost>> GetLatestAsync(int count)
        => blogService.GetLatestAsync(count);

    public Task<IReadOnlyList<BlogPost>> SearchPostsAsync(string? query)
        => blogService.SearchPostsAsync(query);

    public Task<BlogPost?> GetBySlugAsync(string slug, bool localize = false, string? language = null)
        => blogService.GetBySlugAsync(slug, GetCurrentUser()?.UserName, localize, language);

    public Task<BlogPost?> GetBySlugForReadAsync(string slug, string? language = null)
        => blogService.GetBySlugForReadAsync(slug, GetCurrentUser()?.UserName, language);

    public Task<BlogPost?> UpdatePostAsync(string slug, string userName, string title, string summary, string body, string tags, string? series, string? thumbnailUrl = null, bool? isDraft = null, string? newSlug = null)
        => blogService.UpdatePostAsync(slug, ResolveUserName(userName), title, summary, body, tags, series, thumbnailUrl, isDraft, newSlug);

    public Task<bool> DeletePostAsync(string slug, string userName)
        => blogService.DeletePostAsync(slug, ResolveUserName(userName));

    public Task<IReadOnlyList<BlogPost>> GetRelatedPostsAsync(string slug, int maxCount)
        => blogService.GetRelatedPostsAsync(slug, maxCount);

    public Task<(BlogPost? Previous, BlogPost? Next)> GetAdjacentPostsAsync(string slug)
        => blogService.GetAdjacentPostsAsync(slug);

    public Task<IReadOnlyList<PostRevisionSummaryResponse>> GetPostRevisionsAsync(string slug)
        => blogService.GetPostRevisionsAsync(slug, GetCurrentUser()?.UserName);

    public Task<PostRevisionResponse?> GetPostRevisionAsync(string slug, int revisionNumber)
        => blogService.GetPostRevisionAsync(slug, revisionNumber, GetCurrentUser()?.UserName);

    public Task<IReadOnlyList<BlogPost>> GetByTagAsync(string tag)
        => blogService.GetByTagAsync(tag);

    public Task<IReadOnlyList<BlogPost>> GetMyPostsAsync(string userName)
        => blogService.GetManageByAuthorAsync(ResolveUserName(userName));

    public Task<IReadOnlyList<BlogPost>> GetByAuthorAsync(string author)
        => blogService.GetByAuthorAsync(author);

    public Task<IReadOnlyList<BlogPost>> GetByAuthorsAsync(IEnumerable<string> authors)
        => blogService.GetByAuthorsAsync(authors);

    public Task<IReadOnlyList<string>> GetTrendingTagsAsync(int topCount)
        => blogService.GetTrendingTagsAsync(topCount);

    public Task<IReadOnlyList<(string Tag, int Count)>> GetTagCloudAsync(int topCount)
        => blogService.GetTagCloudAsync(topCount);

    public Task<IReadOnlyList<(string Author, int Count)>> GetAuthorCloudAsync(int topCount)
        => blogService.GetAuthorCloudAsync(topCount);

    public Task<IReadOnlyList<(string Series, int Count)>> GetSeriesCloudAsync(int topCount)
        => blogService.GetSeriesCloudAsync(topCount);

    public Task<IReadOnlyList<(string Series, int Count, int LikeCount)>> GetPopularSeriesAsync(int topCount)
        => blogService.GetPopularSeriesAsync(topCount);

    public Task<IReadOnlyList<(string Series, int Count, int LikeCount)>> GetSeriesByAuthorAsync(string author, int topCount)
        => blogService.GetSeriesByAuthorAsync(author, topCount);

    public Task<IReadOnlyList<string>> GetSeriesAsync(int topCount)
        => blogService.GetSeriesAsync(topCount);

    public Task<IReadOnlyList<BlogPost>> GetBySeriesAsync(string series)
        => blogService.GetBySeriesAsync(series);

    public Task<BlogPost> CreatePostAsync(string title, string author, string summary, string body, string tags, string? series, string? thumbnailUrl = null, bool isDraft = false, string? slug = null)
        => blogService.CreatePostAsync(title, ResolveUserName(author), summary, body, tags, series, thumbnailUrl, isDraft, slug);

    public Task<bool> ToggleLikeAsync(string slug, string userName)
        => blogService.ToggleLikeAsync(slug, ResolveUserName(userName));

    public Task<bool> ToggleBookmarkAsync(string slug, string userName)
        => blogService.ToggleBookmarkAsync(slug, ResolveUserName(userName));

    public Task<IReadOnlyList<BlogPost>> GetLikedPostsAsync(string userName)
        => blogService.GetLikedPostsAsync(ResolveUserName(userName));

    public Task<IReadOnlyList<BlogPost>> GetBookmarkedPostsAsync(string userName)
        => blogService.GetBookmarkedPostsAsync(ResolveUserName(userName));

    public Task<BlogComment?> AddCommentAsync(string slug, string userName, string displayName, string content, Guid? parentCommentId)
    {
        var user = GetCurrentUser();
        return blogService.AddCommentAsync(
            slug,
            ResolveUserName(userName),
            string.IsNullOrWhiteSpace(user?.DisplayName) ? displayName : user.DisplayName,
            content,
            parentCommentId);
    }

    public Task<bool> RemoveCommentAsync(string slug, Guid commentId, string userName)
        => blogService.RemoveCommentAsync(slug, commentId, ResolveUserName(userName), GetCurrentUser()?.IsAdmin == true);

    public Task<bool> UpdateCommentAsync(string slug, Guid commentId, string userName, string content)
        => blogService.UpdateCommentAsync(slug, commentId, ResolveUserName(userName), content, GetCurrentUser()?.IsAdmin == true);

    public Task<bool> ToggleFollowAsync(string followerUser, string targetUser)
        => authService.ToggleFollowAsync(ResolveUserName(followerUser), targetUser);

    public Task<bool> IsFollowingAsync(string followerUser, string targetUser)
        => authService.IsFollowingAsync(ResolveUserName(followerUser), targetUser);

    public Task<bool> IsKnownUserAsync(string userName)
        => authService.IsKnownUserAsync(userName);

    public Task<AuthUser?> GetUserAsync(string userName)
        => authService.GetUserAsync(userName);

    public Task<IReadOnlyList<AuthUser>> GetUsersAsync(IEnumerable<string> userNames)
        => authService.GetUsersAsync(userNames);

    public Task<AuthUser> ChangeAdminUserNameAsync(string userName, AdminUserNameUpdateRequest request)
        => GetCurrentUser()?.IsAdmin == true
            ? authService.ChangeAdminUserNameAsync(userName, request.UserName)
            : throw new InvalidOperationException("adminRequired");

    public Task<AdminUserUsageResponse> GetAdminUserUsageAsync()
        => GetCurrentUser()?.IsAdmin == true
            ? authService.GetAdminUserUsageAsync()
            : throw new InvalidOperationException("adminRequired");

    public Task<AdminObsidianStorageSettingsResponse> GetAdminObsidianStorageSettingsAsync()
        => GetCurrentUser()?.IsAdmin == true
            ? obsidianStorageQuotaService.GetSettingsAsync()
            : throw new InvalidOperationException("adminRequired");

    public Task<AdminObsidianStorageSettingsResponse> UpdateAdminObsidianStorageSettingsAsync(AdminObsidianStorageSettingsUpdateRequest request)
        => GetCurrentUser()?.IsAdmin == true
            ? obsidianStorageQuotaService.UpdateSettingsAsync(request)
            : throw new InvalidOperationException("adminRequired");

    public Task<IReadOnlyList<string>> GetFollowingAsync(string followerUser)
        => authService.GetFollowingAsync(ResolveUserName(followerUser));

    public Task<IReadOnlyList<string>> GetFollowersAsync(string targetUser)
        => authService.GetFollowersAsync(targetUser);

    public Task<int> GetFollowerCountAsync(string targetUser)
        => authService.GetFollowerCountAsync(targetUser);

    public Task<IReadOnlyList<LlmWikiSearchResult>> SearchLlmWikiAsync(
        string userName,
        string? query,
        int limit,
        int offset = 0,
        int minRelevancePercent = 50,
        string? categoryPath = null)
        => llmWikiService.SearchAsync(ResolveUserName(userName), query, limit, offset, minRelevancePercent, categoryPath);

    public Task<IReadOnlyList<LlmWikiCategorySummary>> GetLlmWikiCategoriesAsync(string userName)
        => llmWikiService.GetCategoriesAsync(ResolveUserName(userName));

    public Task<LlmWikiEntryResponse?> GetLlmWikiEntryAsync(string userName, string idOrSlug)
        => llmWikiService.GetEntryAsync(ResolveUserName(userName), idOrSlug);

    public Task<LlmWikiEntryResponse> RememberLlmWikiAsync(string userName, LlmWikiRememberRequest request)
        => llmWikiService.RememberAsync(ResolveUserName(userName), request);

    public Task<LlmWikiEntryResponse?> UpdateLlmWikiAsync(string userName, string idOrSlug, LlmWikiUpdateRequest request)
        => llmWikiService.UpdateAsync(ResolveUserName(userName), idOrSlug, request);

    public Task<LlmWikiAttachmentResponse?> AddLlmWikiAttachmentAsync(string userName, Guid entryId, LlmWikiAttachmentUploadRequest request)
        => llmWikiService.AddAttachmentAsync(RequireTemplateOwner(userName), entryId, request);

    public Task<bool> DeleteLlmWikiAttachmentAsync(string userName, Guid entryId, Guid attachmentId)
        => llmWikiService.DeleteAttachmentAsync(RequireTemplateOwner(userName), entryId, attachmentId);

    public async Task<SlogsMcpPolicyPromptResponse> GetMcpPolicyPromptAsync()
    {
        var snapshot = await mcpPolicyPromptService.GetAsync();
        return new(snapshot.Version, snapshot.KoreanMarkdown, snapshot.EnglishMarkdown);
    }

    public Task<IReadOnlyList<PublicSkillSummary>> GetPublicSkillsAsync(string? query, int limit)
        => skillRegistryService.ListValidatedAsync(query, limit);

    public Task<string> GetLlmWikiLlmsTextAsync(string userName, int limit)
        => llmWikiService.BuildLlmsTextAsync(ResolveUserName(userName), limit);

    public Task<IReadOnlyList<LlmWikiTokenResponse>> GetLlmWikiTokensAsync(string userName)
        => llmWikiService.GetTokensAsync(ResolveUserName(userName));

    public Task<LlmWikiTokenCreatedResponse> CreateLlmWikiTokenAsync(string userName, string? name, IReadOnlyList<string>? scopes = null)
        => llmWikiService.CreateTokenAsync(ResolveUserName(userName), name, scopes);

    public Task<bool> RevokeLlmWikiTokenAsync(string userName, Guid tokenId)
        => llmWikiService.RevokeTokenAsync(ResolveUserName(userName), tokenId);

    public Task<IReadOnlyList<ObsidianVaultResponse>> GetObsidianVaultsAsync(string userName)
        => obsidianVaultService.GetVaultsAsync(ResolveUserName(userName));

    public Task<ObsidianVaultResponse> GetOrCreateObsidianVaultAsync(string userName, ObsidianVaultCreateRequest request)
        => obsidianVaultService.GetOrCreateVaultAsync(ResolveUserName(userName), request);

    public async Task<bool> DeleteObsidianVaultAsync(string userName, Guid vaultId, ObsidianVaultDeleteRequest request)
        => await obsidianVaultService.DeleteVaultAsync(ResolveUserName(userName), vaultId, request) ?? false;

    public Task<ObsidianVaultStatusResponse?> GetObsidianVaultStatusAsync(string userName, Guid vaultId)
        => obsidianVaultService.GetStatusAsync(ResolveUserName(userName), vaultId);

    public async Task<IReadOnlyList<ObsidianVaultClientResponse>> GetObsidianVaultClientsAsync(string userName, Guid vaultId)
        => await obsidianVaultService.GetClientsAsync(ResolveUserName(userName), vaultId) ?? [];

    private string RequireTemplateOwner(string requestedUser)
    {
        var user = GetCurrentUser() ?? throw new InvalidOperationException("로그인이 필요합니다.");
        if (!string.Equals(user.UserName, requestedUser, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("다른 소유자의 템플릿에 접근할 수 없습니다.");
        return user.UserName;
    }

    private string ResolveUserName(string fallback)
        => GetCurrentUser()?.UserName ?? fallback;

    private AuthUser? GetCurrentUser()
        => SlogsAuthentication.TryCreateUser(httpContextAccessor.HttpContext?.User) ?? authService.CurrentUser;
}
