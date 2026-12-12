using Microsoft.EntityFrameworkCore;

namespace Slogs.Data;

public sealed record LlmWikiRecallEvidence(Guid Id, DateTime UpdatedAt, string SourcePrompt, string Content);

public sealed partial class LlmWikiService
{
    /// <summary>Reads current owner-scoped evidence without changing access statistics or loading history/attachments.</summary>
    public async Task<IReadOnlyDictionary<Guid, LlmWikiRecallEvidence>> GetRecallEvidenceAsync(
        string ownerUserName, IReadOnlyCollection<Guid> entryIds, CancellationToken cancellationToken = default)
    {
        if (entryIds.Count > 30) throw new ArgumentException("RECALL_FACT_LIMIT_EXCEEDED");
        var owner = NormalizeUser(ownerUserName);
        var ids = entryIds.Distinct().ToArray();
        if (string.IsNullOrWhiteSpace(owner) || ids.Length == 0) return new Dictionary<Guid, LlmWikiRecallEvidence>();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.LlmWikiEntries.AsNoTracking()
            .Where(entry => entry.OwnerUserName == owner && ids.Contains(entry.Id))
            .Select(entry => new LlmWikiRecallEvidence(entry.Id, entry.UpdatedAt, entry.SourcePrompt, entry.Content))
            .ToDictionaryAsync(entry => entry.Id, cancellationToken);
    }
}
