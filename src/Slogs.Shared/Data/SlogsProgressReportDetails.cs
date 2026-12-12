using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace Slogs.Data;

public sealed record SlogsProgressGroupDetail(string GroupId, string Status, string Scope,
    string EvidenceReference, DateTimeOffset ObservedAtUtc);
public sealed record SlogsProgressChange(string Summary, string EvidenceReference);
public sealed record SlogsProgressWorkItem(string Id, string Label, string Unit, string Status, string Scope,
    SlogsProgressEvidenceSnapshot Evidence, DateTimeOffset ObservedAtUtc,
    SlogsProgressEvidenceSnapshot? PreviousEvidence = null, string? DenominatorChangeReason = null)
{
    public int? Completed => Evidence?.AuthoritativeCompleted;
    public int? Total => Evidence?.AuthoritativeTotal;
    public decimal? Percentage => Evidence?.EvidenceState == "confirmed" && Completed is { } n && Total is > 0
        ? decimal.Round(100m * n / Total.Value, 2, MidpointRounding.AwayFromZero) : null;
    public long? CompletedDelta => Evidence?.EvidenceState == "confirmed" && PreviousEvidence?.EvidenceState == "confirmed"
        && Total == PreviousEvidence.AuthoritativeTotal && Completed is { } now && PreviousEvidence.AuthoritativeCompleted is { } before
            ? (long)now - before : null;
}
public sealed record SlogsProgressReportDetails(string OverallUnit, string MeasurementNote,
    SlogsProgressGroupDetail[] Groups, SlogsProgressWorkItem[] CurrentWork, SlogsProgressChange[] Changes);

internal static class SlogsProgressReportDetailsContract
{
    internal static string KoreanDisplayTime(DateTimeOffset instant) =>
        instant.ToOffset(TimeSpan.FromHours(9)).ToString("MM-dd HH:mm 'KST'", CultureInfo.InvariantCulture);
    private static readonly string[] GroupStatuses = ["verified", "partial", "running", "pending", "failed", "blocked", "unverified"];
    private static readonly string[] WorkStatuses = ["completed", "running", "pending", "failed", "blocked", "unverified"];
    internal static string StatusLabel(string status) => status switch
    {
        "verified" => "확인 완료", "completed" => "완료", "partial" => "일부 확인", "running" => "진행 중",
        "pending" => "대기", "failed" => "실패", "blocked" => "중단", "unverified" => "미확인", _ => status
    };

    internal static bool SameScope(SlogsProgressReportDetails? left, SlogsProgressReportDetails? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return left.OverallUnit == right.OverallUnit
            && (left.Groups ?? []).Where(g => g is not null).Select(g => (g.GroupId, g.Scope)).SequenceEqual((right.Groups ?? []).Where(g => g is not null).Select(g => (g.GroupId, g.Scope)))
            && (left.CurrentWork ?? []).Where(w => w is not null).Select(w => (w.Id, w.Unit, w.Scope))
                .SequenceEqual((right.CurrentWork ?? []).Where(w => w is not null).Select(w => (w.Id, w.Unit, w.Scope)));
    }

    internal static void Validate(SlogsProgressReportInput report, Action<string> fail)
    {
        if (report.Details is not { } d) return; // Archived v2 reports stay readable.
        if (string.IsNullOrWhiteSpace(d.OverallUnit) || string.IsNullOrWhiteSpace(d.MeasurementNote)) fail("progress.details.unit.missing");
        var groups = d.Groups ?? [];
        var expected = (report.PresentationGroups ?? []).Where(g => g is not null).Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        if (groups.Any(g => g is null) || groups.Where(g => g is not null).Select(g => g.GroupId).Distinct(StringComparer.Ordinal).Count() != groups.Length
            || !expected.SetEquals(groups.Where(g => g is not null).Select(g => g.GroupId))) fail("progress.details.groups.coverage.invalid");
        foreach (var group in groups.Where(g => g is not null))
            if (!GroupStatuses.Contains(group.Status) || string.IsNullOrWhiteSpace(group.Scope)
                || string.IsNullOrWhiteSpace(group.EvidenceReference) || group.ObservedAtUtc == default) fail("progress.details.group.invalid");
        var work = d.CurrentWork ?? [];
        if (d.CurrentWork is null || !report.ClaimsGoalComplete && work.Length == 0) fail("progress.details.work.missing");
        if (work.Any(w => w is null) || work.Where(w => w is not null).Select(w => w.Id).Distinct(StringComparer.Ordinal).Count() != work.Length)
            fail("progress.details.work.duplicate");
        foreach (var item in work.Where(w => w is not null))
        {
            if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Label) || string.IsNullOrWhiteSpace(item.Unit)
                || string.IsNullOrWhiteSpace(item.Scope) || !WorkStatuses.Contains(item.Status) || item.ObservedAtUtc == default)
                fail("progress.details.work.invalid");
            Evidence(item.Evidence, item.Id, fail);
            if (item.PreviousEvidence is { } previous)
            {
                Evidence(previous, item.Id, fail);
                if (item.Evidence?.EvidenceState == "confirmed" && previous.EvidenceState == "confirmed"
                    && item.Total != previous.AuthoritativeTotal && string.IsNullOrWhiteSpace(item.DenominatorChangeReason))
                    fail("progress.details.work.denominator-change.unexplained");
            }
            if (item.Status == "completed" && (item.Evidence?.EvidenceState != "confirmed" || item.Total is null || item.Completed != item.Total))
                fail("progress.details.work.completion.unproven");
        }
        if (d.Changes is null || d.Changes.Any(c => c is null || string.IsNullOrWhiteSpace(c.Summary) || string.IsNullOrWhiteSpace(c.EvidenceReference)))
            fail("progress.details.changes.invalid");
        if ((groups.Any(g => g?.Status is "failed" or "blocked") || work.Any(w => w?.Status is "failed" or "blocked"))
            && (report.FailureClassifications?.Length ?? 0) == 0) fail("progress.details.failure.missing");
        if (report.ClaimsGoalComplete && (groups.Any(g => g?.Status != "verified") || work.Any(w => w?.Status != "completed")))
            fail("progress.details.completion.unproven");
    }

    private static void Evidence(SlogsProgressEvidenceSnapshot? evidence, string id, Action<string> fail)
    {
        if (evidence is null || evidence.Id != id || string.IsNullOrWhiteSpace(evidence.EvidenceReference))
        { fail("progress.details.work.evidence.invalid"); return; }
        if (evidence.EvidenceState == "unverified")
        {
            if (evidence.AuthoritativeCompleted is not null || evidence.AuthoritativeTotal is not null || string.IsNullOrWhiteSpace(evidence.EvidenceReason))
                fail("progress.details.work.estimated");
        }
        else if (evidence.EvidenceState != "confirmed" || evidence.AuthoritativeCompleted is null || evidence.AuthoritativeTotal is null
            || evidence.AuthoritativeCompleted < 0 || evidence.AuthoritativeTotal < 0 || evidence.AuthoritativeCompleted > evidence.AuthoritativeTotal)
            fail("progress.details.work.counts.invalid");
    }

    internal static void AppendDetails(StringBuilder text, SlogsProgressReportDetails details, Func<string?, string> cell)
    {
        text.Append('\n').Append(cell(details.MeasurementNote)).Append("\n\n| 현재 작업 | 완료량 | 직전 대비 | 상태·범위 |\n| --- | ---: | ---: | --- |\n");
        foreach (var item in (details.CurrentWork ?? []).Where(w => w is not null))
        {
            text.Append("| ").Append(cell(item.Label)).Append(" | ");
            if (item.Evidence?.EvidenceState == "confirmed" && item.Completed is { } n && item.Total is { } total)
            {
                text.Append(n).Append('/').Append(total).Append(' ').Append(cell(item.Unit));
                if (item.Percentage is { } percentage) text.Append(" (").Append(percentage.ToString("F2", CultureInfo.InvariantCulture)).Append("%)");
            }
            else text.Append("미확인: ").Append(cell(item.Evidence?.EvidenceReason));
            text.Append(" | ");
            if (item.CompletedDelta is { } delta) text.Append(delta > 0 ? "+" : "").Append(delta).Append(' ').Append(cell(item.Unit));
            else if (item.PreviousEvidence is { EvidenceState: "confirmed" } previous && item.Evidence?.EvidenceState == "confirmed" && item.Total != previous.AuthoritativeTotal)
                text.Append("전체 ").Append(previous.AuthoritativeTotal).Append('→').Append(item.Total).Append(": ").Append(cell(item.DenominatorChangeReason));
            else text.Append('—');
            text.Append(" | ").Append(cell(StatusLabel(item.Status) + " · " + item.Scope)).Append(" · ")
                .Append(KoreanDisplayTime(item.ObservedAtUtc)).Append(" |\n");
        }
        if (details.Changes is { Length: > 0 })
        {
            text.Append("\n직전 보고 이후:\n");
            foreach (var change in details.Changes.Where(c => c is not null)) text.Append("\n- ").Append(cell(change.Summary)).Append('\n');
        }
    }
}
