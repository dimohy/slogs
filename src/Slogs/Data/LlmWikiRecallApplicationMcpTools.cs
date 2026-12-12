using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace Slogs.Data;

public sealed partial class LlmWikiMcpTools
{
    [McpServerTool(Name = "llm_wiki_validate_recall_application")]
    [Description("Before repeated diagnosis, a user question, or stopping after a tool denial, search the failure's operation and global preferences, read applicable entries, then validate the next decision. For event=tool-denied require toolRejection recovery assessment, bind readEntryIds to requiredEntryIds, and reject stopping while an authorized permitted alternative exists. Checks current owner DB versions and quotes; does not intercept every host or grant permissions.")]
    public async Task<string> ValidateRecallApplicationAsync(
        [Description("JSON schemaVersion=1, retrievalStatus, claimsNoPriorFeedback, requiredEntryIds[], facts[{id,entryId,entryVersion,readVerified,scope,statement,preferredFirstTargets[]}], nextAction{kind,target,usesFactIds[],asksToReconfirmFactIds[],contraryEvidenceReference,overridesUserWithAutomaticNegative,expandsBeyondUserScope}. For event=tool-denied include toolRejection{schemaVersion:1,operation,denialEvidenceReference,recallStatus,recallEvidenceReference,readEntryIds[],alternatives[{id,kind,authorized,availability:allowed/forbidden/unavailable,target,evidenceReference}],decision:execute-alternative/report-blocked/report-recovered,selectedAlternativeId,scopePreserved:true,protectedInputsPreserved:true,claimsDeleted:false}. A recovered quarantine additionally needs actionEvidenceReference,verificationEvidenceReference,manualDeletionPath,userGuidance. Blocked needs blockedReason and no permitted authorized alternative. Reconfirmation requires changedFactIds and reconfirmationReason. Never include secrets.")] string reportJson,
        [Description(ReviewHelp)] string? sessionReviewJson = null)
    {
        var user = RequireUser();
        var stopwatch = Stopwatch.StartNew();
        var response = await ValidateRecallApplicationCoreAsync(user.UserName, reportJson);
        var failures = await SessionReviewErrorsAsync(user.UserName, sessionReviewJson, completing: false);
        if (failures.Count != 0)
        {
            var checkedResult = System.Text.Json.Nodes.JsonNode.Parse(response)!.AsObject();
            checkedResult["passed"] = false;
            foreach (var error in failures) checkedResult["failureIds"]!.AsArray().Add(error);
            response = checkedResult.ToJsonString();
        }
        using var result = JsonDocument.Parse(response);
        return await RecordPolicyValidationAsync(user, "llm_wiki_validate_recall_application", "recall application validation",
            stopwatch.Elapsed, response, result.RootElement.GetProperty("passed").GetBoolean());
    }

    public async Task<string> ValidateRecallApplicationCoreAsync(string ownerUserName, string reportJson)
    {
        if (reportJson.Length > 100_000) throw new ArgumentException("RECALL_REPORT_TOO_LARGE");
        var failures = SlogsRecallApplicationContract.EvaluateJson(reportJson).ToList();
        var databaseChecked = false;
        if (failures.Count == 0)
        {
            using var document = JsonDocument.Parse(reportJson);
            var facts = document.RootElement.GetProperty("facts").EnumerateArray().ToArray();
            if (facts.Length > 30) throw new ArgumentException("RECALL_FACT_LIMIT_EXCEEDED");
            var entries = await llmWikiService.GetRecallEvidenceAsync(ownerUserName,
                facts.Select(fact => Guid.Parse(fact.GetProperty("entryId").GetString()!)).ToArray());
            foreach (var fact in facts)
            {
                if (!entries.TryGetValue(Guid.Parse(fact.GetProperty("entryId").GetString()!), out var entry))
                { failures.Add("RECALL_ENTRY_NOT_FOUND"); continue; }
                if (!DateTimeOffset.TryParse(fact.GetProperty("entryVersion").GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var version)
                    || version.UtcDateTime != DateTime.SpecifyKind(entry.UpdatedAt, DateTimeKind.Utc))
                    failures.Add("RECALL_ENTRY_STALE");
                var quote = fact.GetProperty("statement").GetString()!;
                if (!entry.SourcePrompt.Contains(quote, StringComparison.Ordinal) && !entry.Content.Contains(quote, StringComparison.Ordinal))
                    failures.Add("RECALL_STATEMENT_NOT_FOUND");
            }
            databaseChecked = facts.Length > 0;
        }
        var response = JsonSerializer.Serialize(new { passed = failures.Count == 0, failureIds = failures.Distinct().Order().ToArray(),
            guidance = failures.Any(failure => failure.StartsWith("RECOVERY_", StringComparison.Ordinal))
                ? "작업의 실패 동작과 전역 선호를 좁혀 검색하고 적용할 기억을 읽으세요. 허용된 대안이 있으면 실행·검증 후 보고하고, 삭제 예정 폴더로 옮겼다면 경로와 수동 삭제 방법을 안내하세요. 이동 자체가 금지되면 우회하지 말고 그 근거를 남기세요. toolRejection을 보완하고 다시 검사하세요." : null,
            ownerDatabaseChecked = databaseChecked, omittedMemoryDiscovery = false, agentReadingProven = false, allAgentsAutomaticallyEnforced = false });
        return response;
    }
}
