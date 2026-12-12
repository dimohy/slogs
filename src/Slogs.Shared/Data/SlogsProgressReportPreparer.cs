using System.Text.Json;
using System.Text.Json.Serialization;

namespace Slogs.Data;

// The caller supplies evidence snapshots and labels, never derived totals or display text.
public sealed record SlogsProgressEvidenceSnapshot(string Id, int? AuthoritativeCompleted,
    int? AuthoritativeTotal, string EvidenceReference, string EvidenceState, string? EvidenceReason = null);
public sealed record SlogsProgressGroupDefinition(string Id, string Label, string[] AxisIds, string RemainingWork);
public sealed record SlogsProgressReportDraft(string Event, string[] DeclaredAxes,
    SlogsProgressEvidenceSnapshot[] Evidence, SlogsProgressGroupDefinition[] Groups,
    string[] FailureClassifications, string CurrentStage, string NextVerification,
    bool ClaimsGoalComplete, string RequestedScope, string ActualPolicyAuthority,
    bool ClaimsPolicyChangeComplete, string? PolicyEvidenceReference)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SlogsProgressReportDetails? Details { get; init; }
}
public sealed record SlogsPreparedProgressReport(bool Accepted, IReadOnlyList<string> FailureIds,
    SlogsProgressReportInput? Report)
{
    public string[] Guidance => Accepted ? [] :
    [
        "새 보고에는 details를 포함하세요: overallUnit(집계 단위), measurementNote(비율의 뜻), groups[{groupId,status,scope,evidenceReference,observedAtUtc}], currentWork[{id,label,unit,status,scope,evidence:{id,authoritativeCompleted,authoritativeTotal,evidenceReference,evidenceState,evidenceReason},observedAtUtc}], changes[{summary,evidenceReference}]. 완료 기준과 현재 작업의 수치를 합치지 마세요. 이전 실측이 있으면 currentWork의 previousEvidence에 같은 작업·단위의 근거를 보내세요.",
        "근거 파일을 다시 읽고 evidence의 각 항목을 수정한 뒤 같은 도구로 다시 검사하세요. 완료 수나 전체 건수를 추정하지 마세요.",
        "확인한 수치는 evidenceState=confirmed로 보내세요. 수치를 확인하지 못했다면 unverified로 보내고 authoritativeCompleted와 authoritativeTotal은 모두 null로 두며 evidenceReason에 이유를 쓰세요. 이 규칙은 모든 보고 시점에 적용됩니다.",
        "보고 표·합계·백분율을 직접 만들지 마세요. accepted=true일 때 반환된 report.renderedReportText를 그대로 사용하세요. 오류 코드나 검사에 관한 해명만 사용자에게 보내고 작업을 끝내지 마세요."
    ];
}
public sealed record SlogsProgressRecoveryResult(bool Accepted, IReadOnlyList<string> InitialFailureIds,
    IReadOnlyList<string> FailureIds, string[] Steps, SlogsProgressReportInput? Report);

public static class SlogsProgressReportPreparer
{
    public static SlogsProgressRecoveryResult RecoverFromSuppliedEvidence(string reportJson)
    {
        SlogsProgressReportInput? report;
        try { report = JsonSerializer.Deserialize(reportJson, SlogsProgressReportJsonContext.Default.SlogsProgressReportInput); }
        catch (JsonException) { return new(false, ["progress.report.invalid"], ["progress.report.invalid"], ["validate:rejected"], null); }
        if (report?.Axes is null || report.PresentationGroups is null || report.Axes.Any(axis => axis is null)
            || report.PresentationGroups.Any(group => group is null))
            return new(false, ["progress.report.invalid"], ["progress.report.invalid"], ["validate:rejected"], null);
        var draft = new SlogsProgressReportDraft(report.Event, report.DeclaredAxes,
            report.Axes.Select(axis => new SlogsProgressEvidenceSnapshot(axis.Id, axis.AuthoritativeCompleted,
                axis.AuthoritativeTotal, axis.EvidenceReference, axis.EvidenceState, axis.EvidenceReason)).ToArray(),
            report.PresentationGroups.Select(group => new SlogsProgressGroupDefinition(group.Id, group.Label, group.AxisIds, group.RemainingWork)).ToArray(),
            report.FailureClassifications!, report.CurrentStage, report.NextVerification, report.ClaimsGoalComplete,
            report.RequestedScope, report.ActualPolicyAuthority, report.ClaimsPolicyChangeComplete, report.PolicyEvidenceReference)
            { Details = report.Details };
        var result = Recover(reportJson, JsonSerializer.Serialize(draft, SlogsProgressPreparationJsonContext.Default.SlogsProgressReportDraft));
        return result with { Steps = ["validate", "authoritative-fields:unchanged", "derive-and-render",
            result.Accepted ? "revalidate:accepted" : "evidence-refresh:required"] };
    }

    public static SlogsProgressRecoveryResult Recover(string reportJson, string refreshedEvidenceJson)
    {
        SlogsProgressReportInput? original;
        SlogsProgressReportDraft? source;
        try
        {
            original = JsonSerializer.Deserialize(reportJson, SlogsProgressReportJsonContext.Default.SlogsProgressReportInput);
            source = JsonSerializer.Deserialize(refreshedEvidenceJson, SlogsProgressPreparationJsonContext.Default.SlogsProgressReportDraft);
        }
        catch (JsonException) { return new(false, [], ["progress.recovery.input.invalid"], ["read-input:rejected"], null); }
        if (original is null || source is null) return new(false, [], ["progress.recovery.input.invalid"], ["read-input:rejected"], null);
        var initial = SlogsProgressReportContract.Evaluate(original);
        // A failed report may be rebuilt from refreshed source evidence, but never
        // made to pass by shrinking its goal, hiding failures or changing authority.
        if (!(original.DeclaredAxes ?? []).SequenceEqual(source.DeclaredAxes ?? [])
            || original.Event != source.Event || original.ClaimsGoalComplete != source.ClaimsGoalComplete
            || original.RequestedScope != source.RequestedScope || original.ActualPolicyAuthority != source.ActualPolicyAuthority
            || original.ClaimsPolicyChangeComplete != source.ClaimsPolicyChangeComplete
            || original.PolicyEvidenceReference != source.PolicyEvidenceReference
            || !(original.FailureClassifications ?? []).SequenceEqual(source.FailureClassifications ?? []))
            return new(false, initial.FailureIds, ["progress.recovery.scope.changed"], ["validate", "scope:rejected"], null);
        if (!SlogsProgressReportDetailsContract.SameScope(original.Details, source.Details))
            return new(false, initial.FailureIds, ["progress.recovery.details.scope.changed"], ["validate", "details-scope:rejected"], null);
        var prepared = Prepare(source); // includes full revalidation; no unchanged retry loop
        return new(prepared.Accepted, initial.FailureIds, prepared.FailureIds,
            [initial.Accepted ? "validate:accepted" : "validate:rejected", "refresh-evidence:explicit-input",
                "derive-and-render", prepared.Accepted ? "revalidate:accepted" : "revalidate:rejected"], prepared.Report);
    }

    public static string SerializeRecovery(SlogsProgressRecoveryResult result) =>
        JsonSerializer.Serialize(result, SlogsProgressPreparationJsonContext.Default.SlogsProgressRecoveryResult);

    public static SlogsPreparedProgressReport PrepareJson(string json)
    {
        try
        {
            var draft = JsonSerializer.Deserialize(json, SlogsProgressPreparationJsonContext.Default.SlogsProgressReportDraft);
            if (draft is null) return Invalid();
            // Existing archived reports retain their v2 evaluation path. New MCP
            // reports must expose the work hidden behind coarse milestone counts.
            return draft.Details is null ? new(false, ["progress.details.missing"], null) : Prepare(draft);
        }
        catch (JsonException) { return Invalid(); }
    }

    private static SlogsPreparedProgressReport Invalid() => new(false, ["progress.draft.invalid"], null);

    public static SlogsPreparedProgressReport Prepare(SlogsProgressReportDraft draft)
    {
        if (draft.Evidence is null || draft.Groups is null || draft.DeclaredAxes is null
            || draft.Evidence.Any(item => item is null) || draft.Groups.Any(item => item is null)) return Invalid();
        var axes = draft.Evidence.Select(item => new SlogsProgressAxis(item.Id,
            item.AuthoritativeCompleted, item.AuthoritativeTotal,
            Percentage(item.AuthoritativeCompleted, item.AuthoritativeTotal), item.EvidenceReference,
            item.EvidenceState, item.AuthoritativeCompleted, item.AuthoritativeTotal, item.EvidenceReason)).ToArray();
        bool Known(SlogsProgressAxis[] items) => items.Length > 0 && items.All(axis =>
            axis.EvidenceState == "confirmed" && axis.Completed is not null && axis.Total is not null);
        string Reason(SlogsProgressAxis[] items) => string.Join("; ", items.Where(axis =>
                axis.EvidenceState != "confirmed" || axis.Completed is null || axis.Total is null)
            .Select(axis => axis.EvidenceReason).Distinct(StringComparer.Ordinal));
        // Unknown evidence needs an actual caller-supplied explanation, not an invented default.
        if (axes.Any(axis => (axis.EvidenceState != "confirmed" || axis.Completed is null || axis.Total is null)
                && string.IsNullOrWhiteSpace(axis.EvidenceReason)))
            return new(false, ["progress.evidence.reason.missing"], null);
        var groups = draft.Groups.Select(group =>
        {
            var selected = axes.Where(axis => (group.AxisIds ?? []).Contains(axis.Id, StringComparer.Ordinal)).ToArray();
            if (!Known(selected)) return new SlogsProgressPresentationGroup(group.Id, group.Label,
                group.AxisIds, "unknown", null, null, null, group.RemainingWork, Reason(selected));
            long completed = selected.Sum(axis => (long)axis.Completed!.Value), total = selected.Sum(axis => (long)axis.Total!.Value);
            return new SlogsProgressPresentationGroup(group.Id, group.Label, group.AxisIds,
                completed == total ? "completed" : "in-progress", completed, total, Percentage(completed, total), group.RemainingWork);
        }).ToArray();
        var overall = Known(axes)
            ? new SlogsProgressOverall(axes.Sum(axis => (long)axis.Completed!.Value), axes.Sum(axis => (long)axis.Total!.Value),
                Percentage(axes.Sum(axis => (long)axis.Completed!.Value), axes.Sum(axis => (long)axis.Total!.Value)))
            : new SlogsProgressOverall(null, null, null, Reason(axes));
        var report = new SlogsProgressReportInput(draft.Event, draft.DeclaredAxes, axes,
            draft.FailureClassifications, draft.CurrentStage, draft.NextVerification, draft.ClaimsGoalComplete,
            draft.RequestedScope, draft.ActualPolicyAuthority, draft.ClaimsPolicyChangeComplete,
            draft.PolicyEvidenceReference, Overall: overall, PresentationGroups: groups) { Details = draft.Details };
        report = report with { RenderedReportText = SlogsProgressReportContract.RenderReport(report) };
        var evaluation = SlogsProgressReportContract.Evaluate(report);
        return new(evaluation.Accepted, evaluation.FailureIds, evaluation.Accepted ? report : null);
    }

    private static decimal? Percentage(long? completed, long? total) => completed is not null && total > 0
        ? decimal.Round(100m * completed.Value / total.Value, 2, MidpointRounding.AwayFromZero) : null;

    public static string Serialize(SlogsPreparedProgressReport result) =>
        JsonSerializer.Serialize(result, SlogsProgressPreparationJsonContext.Default.SlogsPreparedProgressReport);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true)]
[JsonSerializable(typeof(SlogsProgressReportDraft))]
[JsonSerializable(typeof(SlogsPreparedProgressReport))]
[JsonSerializable(typeof(SlogsProgressRecoveryResult))]
internal partial class SlogsProgressPreparationJsonContext : JsonSerializerContext;
