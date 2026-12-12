using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Slogs.Data;

public sealed partial class LlmWikiMcpTools
{
    [McpServerTool(Name = "llm_wiki_pending_corrections", ReadOnly = true)]
    [Description("Recover this owner's unfinished private corrections first. decisionText contains only the reusable rule supplied for recovery. Old digest-only intakes have no recoverable text. Process the rows then list again.")]
    public async Task<string> PendingCorrectionsAsync(int limit = 30, bool durableOnly = false)
    {
        var user = RequireUser();
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        var rows = await llmWikiService.PendingCorrectionsAsync(user.UserName, limit, durableOnly);
        return JsonSerializer.Serialize(rows, SessionJson);
    }

    [McpServerTool(Name = "llm_wiki_assess_correction")]
    [Description("After capture or find_related returns turnId and candidateId, bind the exact private category and durable decision sentence before writing. Additional distinct corrections from that same intake use separate candidate IDs. Do not send sensitive or one-off content. Use validate_capture_completion to resolve a non-durable intake with an explicit skip reason.")]
    public async Task<string> AssessCorrectionAsync(Guid turnId, string candidateId, string categoryPath, string decisionText,
        [Description("Read the matching private entry and bind its id to merge/reuse it.")] Guid? targetEntryId = null,
        [Description("When entries exist in this category but a different topic or scope genuinely needs its own entry, explain the difference.")] string? distinctTopicReason = null)
    {
        var owner = RequireUser().UserName;
        return await TrackMemoryRequestAsync(owner, "assess_correction",
            () => AssessCorrectionCoreAsync(owner, turnId, candidateId, categoryPath, decisionText, targetEntryId, distinctTopicReason), turnId);
    }

    private async Task<string> AssessCorrectionCoreAsync(string owner, Guid turnId, string candidateId, string categoryPath,
        string decisionText, Guid? targetEntryId, string? distinctTopicReason)
    {
        if (turnId == Guid.Empty || string.IsNullOrWhiteSpace(candidateId) || candidateId.Length > 100 ||
            string.IsNullOrWhiteSpace(categoryPath) || categoryPath.Length > 240 ||
            string.IsNullOrWhiteSpace(decisionText) || decisionText.Length > 2000)
            throw new ArgumentException("CORRECTION_ID_CATEGORY_AND_DECISION_REQUIRED");
        categoryPath = LlmWikiService.NormalizeCategoryFilter(categoryPath);
        if (categoryPath.Length == 0) throw new ArgumentException("CORRECTION_CATEGORY_REQUIRED");
        var rows = await llmWikiService.GetCorrectionTurnAsync(owner, turnId);
        if (rows.Count == 0)
            throw new InvalidOperationException("CORRECTION_INTAKE_NOT_FOUND");
        var targets = await llmWikiService.CorrectionTargetsAsync(owner, categoryPath, targetEntryId);
        if (targetEntryId.HasValue && (targets.Count != 1 || distinctTopicReason is not null))
            throw new ArgumentException("CORRECTION_TARGET_INVALID_FOR_OWNER_OR_CATEGORY");
        if (!targetEntryId.HasValue && targets.Count > 0 && string.IsNullOrWhiteSpace(distinctTopicReason))
        {
            if (rows.Any(r => r.Key == candidateId && !r.Verified))
                await llmWikiService.StageCorrectionAsync(owner, turnId, candidateId, categoryPath, decisionText);
            await llmWikiService.RecordMemoryActivityAsync(owner, "assess_correction", "target_choice_required", turnId);
            return JsonSerializer.Serialize(new { assessed = false, requiresTargetChoice = true,
                candidates = targets.Select(t => new { entryId = t.Id, title = t.Title }),
                guidance = "Read matching entries. Select targetEntryId for the same topic and scope, or give distinctTopicReason for a genuinely different decision. Then call assess again." });
        }
        await llmWikiService.AssessCorrectionAsync(owner, turnId, candidateId, categoryPath, decisionText, targetEntryId);
        return CorrectionStatus(turnId, await llmWikiService.GetCorrectionTurnAsync(owner, turnId));
    }

    [McpServerTool(Name = "llm_wiki_check_correction_turn", ReadOnly = true)]
    [Description("Read the durable status of one Slogs intake. A missing intake or any unresolved candidate prevents completion. Only this owner's verified private entry IDs are returned.")]
    public async Task<string> CheckCorrectionTurnAsync(Guid turnId)
    {
        var user = RequireUser();
        var rows = await llmWikiService.GetCorrectionTurnAsync(user.UserName, turnId);
        var completed = rows.Count > 0 && rows.All(row => row.Verified);
        var outcome = completed ? "complete" : rows.Count == 0 ? "unknown_intake" : "unfinished";
        await llmWikiService.RecordMemoryActivityAsync(user.UserName, "check_correction_turn",
            outcome, turnId: rows.Count > 0 ? turnId : null, succeeded: completed);
        return CorrectionStatus(turnId, rows);
    }

    [McpServerTool(Name = "llm_wiki_commit_correction")]
    [Description("Finish a durable correction from capture. For a new rule pass turnId, candidateId and activation. Read the matching entry before merging. The server verifies private storage and readback in one transaction. Retry rejected calls with the same IDs. Include the returned entryId and version in sessionReviewJson, even if the initial rule list was empty.")]
    public async Task<string> CommitCorrectionAsync(Guid turnId, string candidateId,
        [Description("Read the matching private entry first. Pass its ID and updated timestamp when merging.")] Guid? targetEntryId = null,
        [Description("Exact updated timestamp returned by llm_wiki_read. Required with targetEntryId; omit for a new rule.")]
        DateTime? expectedVersion = null,
        [Description("When merging, supply all still-valid content. An explicit empty value replaces both current texts with the new rule unless mergedPrompt is supplied. Omit for a new rule.")] string? retainedContent = null,
        [Description("Optional Source Prompt override for a merge. Omit for a new rule.")] string? mergedPrompt = null,
        [Description("Optional entry title. A full replacement refreshes a title that was generated from the rule.")] string? title = null,
        [Description("Legacy JSON string with useWhen, avoidWhen, and scope. Supply activation or activationJson, never both.")] string? activationJson = null,
        [Description("Only when this is a distinct topic in an occupied category.")] string? distinctTopicReason = null,
        [Description("For a new rule supply this object with useWhen, avoidWhen, and scope. Omit to keep an existing profile.")] LlmWikiActivationProfile? activation = null)
    {
        var owner = RequireUser().UserName;
        return await TrackMemoryRequestAsync(owner, "commit_correction",
            () => CommitCorrectionCoreAsync(owner, turnId, candidateId, targetEntryId, expectedVersion,
                retainedContent, mergedPrompt, title, activationJson, distinctTopicReason, activation), turnId);
    }

    private async Task<string> CommitCorrectionCoreAsync(string owner, Guid turnId, string candidateId,
        Guid? targetEntryId, DateTime? expectedVersion, string? retainedContent, string? mergedPrompt,
        string? title, string? activationJson, string? distinctTopicReason, LlmWikiActivationProfile? activation)
    {
        var rows = await llmWikiService.GetCorrectionTurnAsync(owner, turnId);
        var row = rows.SingleOrDefault(r => r.Key == candidateId) ?? throw new ArgumentException("CORRECTION_INTAKE_NOT_FOUND");
        if (row.Verified)
        {
            if (row.EntryId is not Guid id || await llmWikiService.GetEntryAsync(owner, id.ToString()) is not { IsPublic: false } verifiedEntry)
                throw new InvalidOperationException("CORRECTION_VERIFIED_PRIVATE_ENTRY_UNAVAILABLE");
            await llmWikiService.RecordMemoryActivityAsync(owner, "commit_correction", "verified_replay", turnId, id);
            return JsonSerializer.Serialize(new { saved = true, entryId = id, version = verifiedEntry.UpdatedAt, turnComplete = rows.All(r => r.Verified) });
        }
        var decision = row.PendingDecision ?? throw new ArgumentException("CORRECTION_DECISION_REQUIRED: capture the reusable rule or assess this legacy intake with its original wording");
        targetEntryId ??= row.TargetEntryId;
        if (targetEntryId.HasValue != expectedVersion.HasValue)
            throw new ArgumentException("CORRECTION_TARGET_AND_EXPECTED_VERSION_REQUIRED");
        if (activation is not null && activationJson is not null)
            throw new McpException("CORRECTION_ACTIVATION_AMBIGUOUS: Keep activation and omit activationJson, or supply activationJson alone.");
        try
        {
            if (activation is null)
                activation = ParseActivationJson(activationJson);
            else
                activation.Validate();
        }
        catch (Exception error) when (error is ArgumentException or JsonException)
        {
            throw new McpException("CORRECTION_ACTIVATION_INVALID: To keep the existing profile, omit activation and activationJson. " +
                "To create or change it, supply activation with nonempty single-line useWhen, avoidWhen and scope within 240, 240 and 120 characters. " +
                "Retry with the same turnId and candidateId.");
        }
        if (targetEntryId is null && (retainedContent is not null || mergedPrompt is not null))
            throw new McpException("CORRECTION_EXISTING_TARGET_REQUIRED: Omit retainedContent and mergedPrompt for a new rule. To merge, read the matching entry and supply targetEntryId and expectedVersion. Retry with the same turnId and candidateId.");
        var assessment = await AssessCorrectionCoreAsync(owner, turnId, candidateId, row.Category, decision, targetEntryId, distinctTopicReason);
        using var result = JsonDocument.Parse(assessment);
        if (result.RootElement.TryGetProperty("requiresTargetChoice", out _)) return assessment;
        var replacesCurrentDecision = retainedContent is not null && string.IsNullOrWhiteSpace(retainedContent);
        var binding = new LlmWikiCorrectionWrite(turnId,
            row with { DecisionHash = DecisionHash(decision), TargetEntryId = targetEntryId }, replacesCurrentDecision);
        LlmWikiEntryResponse saved;
        if (targetEntryId is Guid target)
        {
            var current = await llmWikiService.GetEntryAsync(owner, target.ToString());
            if (current is not { IsPublic: false } || current.CategoryPath != row.Category)
                throw new ArgumentException("CORRECTION_TARGET_INVALID_FOR_OWNER_OR_CATEGORY");
            if (retainedContent is null && !current.Content.Contains(decision, StringComparison.Ordinal))
                throw new ArgumentException("CORRECTION_RETAINED_CONTENT_REQUIRED: read the selected entry and provide the still-valid content");
            var content = retainedContent ?? current.Content;
            if (!content.Contains(decision, StringComparison.Ordinal))
                content = string.IsNullOrWhiteSpace(content) ? decision : decision + "\n\n" + content;
            var sourcePrompt = mergedPrompt ?? (replacesCurrentDecision
                ? decision
                : LlmWikiActivationProfile.DecisionText(current.SourcePrompt));
            saved = await llmWikiService.UpdateAsync(owner, target.ToString(), new LlmWikiUpdateRequest(
                sourcePrompt, content, title, null, null, null, activation),
                sourceAction: "merge", expectedVersion: expectedVersion, correction: binding) ?? throw new InvalidOperationException("CORRECTION_TARGET_NO_LONGER_EXISTS");
        }
        else
        {
            if (activation is null)
                throw new McpException("CORRECTION_ACTIVATION_REQUIRED: Supply activation with useWhen, avoidWhen and scope for the new rule. Retry with the same turnId and candidateId.");
            saved = await llmWikiService.RememberAsync(owner, new LlmWikiRememberRequest(decision, decision, title, null, row.Category, null, activation),
                protectCorrectionTopic: true, correction: binding);
        }
        rows = await llmWikiService.GetCorrectionTurnAsync(owner, turnId);
        return JsonSerializer.Serialize(new { saved = true, entryId = saved.Id, version = saved.UpdatedAt, turnComplete = rows.All(r => r.Verified) });
    }

    internal static string CorrectionStatus(Guid turn, IReadOnlyList<LlmWikiCorrectionRow> rows)
    {
        var pending = rows.Where(r => !r.Verified).Select(r => r.Key).ToArray();
        return JsonSerializer.Serialize(new { turnId = turn, authority = "slogs-llm-wiki",
            passed = rows.Count > 0 && pending.Length == 0, pendingCandidateIds = pending,
            verifiedEntryIds = rows.Where(r => r.Verified && r.EntryId.HasValue).Select(r => r.EntryId).Distinct() });
    }

    private async Task<(Guid Turn, string Key)> OpenIntakeAsync(string owner, string query, Guid? existingTurn,
        string? correctionCategoryPath = null, string? correctionDecision = null, string operation = "capture")
    {
        if (correctionCategoryPath is not null || correctionDecision is not null)
        {
            if (string.IsNullOrWhiteSpace(correctionCategoryPath) || correctionCategoryPath.Length > 240 ||
                string.IsNullOrWhiteSpace(correctionDecision) || correctionDecision.Length > 2000)
                throw new ArgumentException("CORRECTION_CATEGORY_AND_SANITIZED_DECISION_REQUIRED");
            correctionCategoryPath = LlmWikiService.NormalizeCategoryFilter(correctionCategoryPath);
            if (correctionCategoryPath.Length == 0) throw new ArgumentException("CORRECTION_CATEGORY_REQUIRED");
        }
        var key = correctionDecision is null ? DecisionHash(query) :
            DecisionHash(JsonSerializer.Serialize(new[] { "durable-correction", correctionCategoryPath, correctionDecision }));
        Guid turn;
        if (existingTurn is Guid existing)
        {
            var rows = await llmWikiService.GetCorrectionTurnAsync(owner, existing);
            var original = rows.SingleOrDefault(r => r.Automatic && !r.Verified)
                ?? throw new ArgumentException("CORRECTION_OPEN_INTAKE_NOT_FOUND");
            turn = existing;
            key = original.Key;
            if (correctionDecision is not null)
                await llmWikiService.StageCorrectionAsync(owner, turn, key, correctionCategoryPath!, correctionDecision);
            else
                await llmWikiService.RecordMemoryActivityAsync(owner, operation, "intake_reused", turn);
        }
        else turn = await llmWikiService.OpenMemoryIntakeAsync(owner, key, correctionCategoryPath ?? "", correctionDecision, operation);
        return (turn, key);
    }

    private static void AppendMemoryIntake(StringBuilder builder, (Guid Turn, string Key) intake, bool durable = false)
    {
        builder.AppendLine().AppendLine("## Private memory intake");
        builder.AppendLine($"turnId: {intake.Turn}").AppendLine($"candidateId: {intake.Key}");
        if (durable)
        {
            builder.AppendLine("Next: llm_wiki_commit_correction. These IDs also recover this private draft after an interruption.");
            return;
        }
        builder.AppendLine("For a durable decision call llm_wiki_assess_correction with these IDs, the private categoryPath and exact decisionText before writing. For a one-off or unauthorized candidate submit a reasoned skip. Use the same turnId and candidate id for llm_wiki_validate_capture_completion. Unfinished items persist in llm_wiki_pending_corrections.");
    }

    internal static string DecisionHash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static string? CheckCorrectionEvidence(LlmWikiCorrectionRow row, SlogsMemoryCaptureCandidate candidate, LlmWikiEntryResponse? entry)
    {
        if (row.Verified && row.EntryId != candidate.EntryId)
            return "CORRECTION_VERIFIED_ENTRY_CHANGED";
        if (candidate.Reason == SlogsMemoryCaptureCompletionContract.UserWithdrawn)
            return !row.Verified && row.EntryId is null && row.Key == candidate.Id && row.Category.Length > 0 &&
                !string.IsNullOrWhiteSpace(row.PendingDecision) && row.PendingDecision == candidate.DecisionText &&
                (row.DecisionHash.Length == 0 || row.DecisionHash == DecisionHash(row.PendingDecision))
                ? null : "CORRECTION_WITHDRAWAL_MISMATCH";
        if (row.DecisionHash.Length == 0)
            return row.Category.Length == 0 && candidate.Action == "skip" && !candidate.Eligible ? null : "CORRECTION_CLASSIFICATION_REQUIRED";
        if (candidate.Action == "skip" || !candidate.Eligible || entry is null || entry.IsPublic)
            return "CORRECTION_PRIVATE_DECISION_REQUIRED";
        if (row.TargetEntryId is Guid target && (entry.Id != target || candidate.Action == "remember"))
            return "CORRECTION_MUST_MERGE_OR_REUSE_SELECTED_ENTRY";
        if (row.Category != entry.CategoryPath || string.IsNullOrWhiteSpace(candidate.DecisionText) ||
            DecisionHash(candidate.DecisionText) != row.DecisionHash || !entry.Content.Contains(candidate.DecisionText, StringComparison.Ordinal))
            return "CORRECTION_DECISION_MISMATCH";
        if (candidate.Action != "reuse" && !entry.Sources.Any(s => s.Action == candidate.Action && s.CreatedAt >= row.RegisteredAt))
            return "CORRECTION_WRITE_PREDATES_INTAKE";
        return null;
    }
}
