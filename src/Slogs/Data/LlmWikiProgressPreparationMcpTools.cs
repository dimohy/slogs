using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;

namespace Slogs.Data;

public sealed partial class LlmWikiMcpTools
{
    [McpServerTool(Name = "llm_wiki_repair_progress_report")]
    [Description("After a progress validation failure, perform one bounded repair from refreshed authoritative evidence. Preserve goal scope, claims, failures and authority. Returns the original failures, recovery steps and only a passing canonical report. A final report includes the same owner-rule check in sessionReview. If evidence remains invalid, return to the source.")]
    public async Task<string> RepairProgressReportAsync(
        [Description("The exact failed report JSON.")] string reportJson,
        [Description("A fresh source draft in the prepare_progress_report contract, obtained by inspecting the authoritative evidence. Not a guessed correction. Preserve event, declaredAxes, scope, claims, failure classifications and authority.")] string refreshedEvidenceJson,
        [Description(ReviewHelp)] string? sessionReviewJson = null)
    {
        var user = RequireUser();
        if (reportJson.Length > 100_000 || refreshedEvidenceJson.Length > 100_000)
            throw new ArgumentException("PROGRESS_REPORT_TOO_LARGE");
        var stopwatch = Stopwatch.StartNew();
        var result = SlogsProgressReportPreparer.Recover(reportJson, refreshedEvidenceJson);
        var policy = await promptService.GetAsync();
        var failures = SlogsProgressReportContract.ValidateMarkdown(policy.KoreanMarkdown);
        if (failures.Count > 0) result = result with { Accepted = false, FailureIds = failures, Report = null };
        var sessionReview = await ReviewFinalProgressAsync(user.UserName, result.Report, sessionReviewJson);
        if (sessionReview is { Passed: false })
            result = result with { Accepted = false, FailureIds = sessionReview.Failures, Report = null };
        var response = await AddProgressResponseContextAsync(user.UserName, result.Report, SlogsProgressReportPreparer.SerializeRecovery(result), sessionReview);
        stopwatch.Stop();
        return await RecordPolicyValidationAsync(user, "llm_wiki_repair_progress_report", "policy progress recovery",
            stopwatch.Elapsed, response, result.Accepted);
    }

    [McpServerTool(Name = "llm_wiki_prepare_progress_report")]
    [Description("Use FIRST for every long-goal report. Supply evidence, groups and details from observed work. Keep activity counts separate from goal milestones and let the tool calculate the display. Accepted output is canonical. For final reports, sessionReview.passed is the same owner-rule check as validate_session_corrections. On failure reread the source. Archived reports remain readable through the existing validator.")]
    public async Task<string> PrepareProgressReportAsync(
        [Description("JSON draft: event,declaredAxes,evidence[{id,authoritativeCompleted,authoritativeTotal,evidenceReference,evidenceState,evidenceReason}],groups[{id,label,axisIds,remainingWork}],failureClassifications,currentStage,nextVerification,claimsGoalComplete,requestedScope,actualPolicyAuthority,claimsPolicyChangeComplete,policyEvidenceReference,details:{overallUnit,measurementNote,groups:[{groupId,status,scope,evidenceReference,observedAtUtc}],currentWork:[{id,label,unit,status,scope,evidence:{id,authoritativeCompleted,authoritativeTotal,evidenceReference,evidenceState,evidenceReason},observedAtUtc,previousEvidence?,denominatorChangeReason?}],changes:[{summary,evidenceReference}]}. Detail groups must cover every presentation group. Group status: verified/partial/running/pending/failed/blocked/unverified;work status: completed/running/pending/failed/blocked/unverified. UTC ISO timestamps and evidence references required. Unknown counts:unverified,both null,reason. Previous evidence must identify the same work;explain denominator changes. Do not supply percentages,delta,totals or rendered text.")] string draftJson,
        [Description(ReviewHelp)] string? sessionReviewJson = null,
        [Description("Use true for display. Return the same validated report.renderedReportText without echoing evidence. Preserves failures, final session review and correction intake. Omit for a complete archival report.")] bool displayOnly = false)
    {
        var user = RequireUser();
        if (draftJson.Length > 100_000) throw new ArgumentException("PROGRESS_DRAFT_TOO_LARGE");
        var stopwatch = Stopwatch.StartNew();
        var prepared = SlogsProgressReportPreparer.PrepareJson(draftJson);
        var policy = await promptService.GetAsync();
        var failures = SlogsProgressReportContract.ValidateMarkdown(policy.KoreanMarkdown);
        if (failures.Count > 0) prepared = new(false, failures, null);
        var sessionReview = await ReviewFinalProgressAsync(user.UserName, prepared.Report, sessionReviewJson);
        if (sessionReview is { Passed: false })
            prepared = prepared with { Accepted = false, FailureIds = sessionReview.Failures, Report = null };
        // Project only after policy and owner review. The full report still binds
        // the correction intake, so changing the display cannot create a new turn.
        var body = displayOnly && prepared is { Accepted: true, Report: { } report }
            ? JsonSerializer.Serialize(new { prepared.Accepted, prepared.FailureIds,
                report = new { report.RenderedReportText }, prepared.Guidance }, SessionJson)
            : SlogsProgressReportPreparer.Serialize(prepared);
        var response = await AddProgressResponseContextAsync(user.UserName, prepared.Report, body, sessionReview);
        stopwatch.Stop();
        return await RecordPolicyValidationAsync(user, "llm_wiki_prepare_progress_report", displayOnly ? "policy progress display" : "policy progress preparation",
            stopwatch.Elapsed, response, prepared.Accepted);
    }

    private async Task<SessionReviewOutcome?> ReviewFinalProgressAsync(string owner, SlogsProgressReportInput? report, string? reviewJson)
    {
        if (report is not ({ ClaimsGoalComplete: true } or { Event: "final" })) return null;
        var failures = await SessionReviewErrorsAsync(owner, reviewJson);
        return new(failures.Count == 0, failures);
    }

    private async Task<string> AddProgressResponseContextAsync(string owner, SlogsProgressReportInput? report, string response, SessionReviewOutcome? sessionReview)
    {
        if (sessionReview is null && report?.Event != "correction") return response;
        var json = JsonNode.Parse(response)!.AsObject();
        if (sessionReview is not null)
            json["sessionReview"] = JsonSerializer.SerializeToNode(sessionReview, SessionJson);
        if (report?.Event == "correction")
        {
            var key = DecisionHash("progress\n" + JsonSerializer.Serialize(report));
            var turn = await llmWikiService.OpenProgressIntakeAsync(owner, key);
            json["correctionIntake"] = new JsonObject { ["turnId"] = turn.ToString(), ["candidateId"] = key,
                ["nextAction"] = "Use this turnId with capture or find_related. Classify the correction, apply the private decision, then validate this intake." };
        }
        return json.ToJsonString();
    }
}
