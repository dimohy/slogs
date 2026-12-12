using System.Net;
using System.Net.Http.Json;

namespace Slogs.Data;

public sealed class ForumReadClient(HttpClient httpClient) : IForumQueries
{
    public async Task<ForumListing> ListAsync(string? board, string? query, bool newest, int page, CancellationToken cancellationToken = default)
        => await httpClient.GetFromJsonAsync(
            $"api/forum/topics?board={Uri.EscapeDataString(board ?? "")}&q={Uri.EscapeDataString(query ?? "")}&newest={newest}&page={page}",
            SlogsJsonSerializerContext.Default.ForumListing, cancellationToken)
            ?? throw new InvalidOperationException("The forum returned an empty listing.");

    public async Task<ForumTopicDetail?> TopicAsync(Guid id, CancellationToken cancellationToken = default, bool localize = true, string? language = null)
    {
        var path = localize ? PostLanguages.Link($"api/forum/topics/{id:D}", language) : $"api/forum/topics/{id:D}?localize=false";
        using var response = await httpClient.GetAsync(path, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(SlogsJsonSerializerContext.Default.ForumTopicDetail, cancellationToken);
    }

    public async Task<ForumTopicSummary[]> RelatedTopicsAsync(Guid postId, CancellationToken cancellationToken = default, string? language = null)
        => await httpClient.GetFromJsonAsync(PostLanguages.Link($"api/forum/logs/{postId:D}/topics", language),
            SlogsJsonSerializerContext.Default.ForumTopicSummaryArray, cancellationToken)
            ?? throw new InvalidOperationException("The forum returned an empty related-topic response.");

    public async Task<ForumTopicView?> RecordViewAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsync($"api/forum/topics/{id:D}/view", null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(SlogsJsonSerializerContext.Default.ForumTopicView, cancellationToken);
    }

    public async Task<ForumInboxItem[]> InboxAsync(CancellationToken cancellationToken = default)
        => await httpClient.GetFromJsonAsync("api/forum/inbox",
            SlogsJsonSerializerContext.Default.ForumInboxItemArray, cancellationToken)
            ?? throw new InvalidOperationException("The forum returned an empty inbox response.");

    public async Task<ForumReportItem[]> ReportsAsync(CancellationToken cancellationToken = default)
        => await httpClient.GetFromJsonAsync("api/forum/reports",
            SlogsJsonSerializerContext.Default.ForumReportItemArray, cancellationToken)
            ?? throw new InvalidOperationException("The forum returned an empty report response.");
}
