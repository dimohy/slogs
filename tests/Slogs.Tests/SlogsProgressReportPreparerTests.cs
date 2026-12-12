using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class SlogsProgressReportPreparerTests
{
    [Fact]
    public void CurrentNullCountFailureIsRejectedAndExplicitSourceCorrectionPasses()
    {
        var draft = Draft() with { Event = "correction" };
        var valid = SlogsProgressReportPreparer.Prepare(draft).Report!;
        var invalid = valid with { Axes = [valid.Axes[0], valid.Axes[1] with
            { Completed = null, Total = null, Percentage = null, AuthoritativeCompleted = null,
              AuthoritativeTotal = null, EvidenceState = "unknown" }] };
        var before = SlogsProgressReportContract.Evaluate(invalid);
        Assert.False(before.Accepted);
        Assert.Contains("progress.counts.missing", before.FailureIds);
        var refreshed = draft with { Evidence = [draft.Evidence[0], draft.Evidence[1] with
            { AuthoritativeCompleted = null, AuthoritativeTotal = null, EvidenceState = "unverified",
              EvidenceReason = "플랫폼 검사의 전체 건수가 아직 정해지지 않았습니다." }] };
        var repaired = SlogsProgressReportPreparer.Recover(System.Text.Json.JsonSerializer.Serialize(invalid),
            System.Text.Json.JsonSerializer.Serialize(refreshed));
        Assert.True(repaired.Accepted);
        Assert.Null(repaired.Report!.Axes[1].Completed);
        Assert.Null(repaired.Report.Overall!.Total);
        Assert.DoesNotContain("미확인/미확인", repaired.Report.RenderedReportText);
        Assert.DoesNotContain("b: ", repaired.Report.RenderedReportText);
        Assert.Contains("아직 계산할 수 없습니다", repaired.Report.RenderedReportText);
        Assert.Contains("실패 및 중단: 없음", repaired.Report.RenderedReportText);
        Assert.False(SlogsProgressReportPreparer.Recover(System.Text.Json.JsonSerializer.Serialize(invalid),
            System.Text.Json.JsonSerializer.Serialize(refreshed with { DeclaredAxes = ["a"] })).Accepted);
    }

    [Fact]
    public void FailedPreparationExplainsHowToFixEvidenceWithoutGuessing()
    {
        var draft = Draft();
        var invalid = draft with { Evidence = [draft.Evidence[0], draft.Evidence[1] with
            { AuthoritativeCompleted = null, AuthoritativeTotal = null, EvidenceState = "unknown",
              EvidenceReason = "전체 범위 미정" }] };
        var result = SlogsProgressReportPreparer.Prepare(invalid);
        Assert.False(result.Accepted);
        Assert.Null(result.Report);
        var response = SlogsProgressReportPreparer.Serialize(result);
        Assert.Contains("guidance", response);
        Assert.Contains("unverified", response);
        Assert.DoesNotContain("보고 자동 검증 통과를 주장하지 않습니다", response);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistingValidatorPathRepairsPresentationButNeverInventsEvidence(bool corruptEvidence)
    {
        var report = SlogsProgressReportPreparer.Prepare(Draft()).Report! with { RenderedReportText = "stale display", Overall = new(999, 999, 100) };
        if (corruptEvidence) report = report with { Axes = report.Axes.Select(axis => axis with { EvidenceState = "unknown" }).ToArray() };
        var result = SlogsProgressReportPreparer.RecoverFromSuppliedEvidence(System.Text.Json.JsonSerializer.Serialize(report));
        Assert.Equal(!corruptEvidence, result.Accepted);
        if (corruptEvidence) { Assert.Null(result.Report); Assert.Contains("evidence-refresh:required", result.Steps); }
        else { Assert.Equal(20m, result.Report!.Overall!.Percentage); Assert.True(SlogsProgressReportContract.Evaluate(result.Report).Accepted); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryRebuildsAndRevalidatesButDoesNotReduceGoalClaims(bool changeClaims)
    {
        var draft = Draft();
        var original = SlogsProgressReportPreparer.Prepare(draft).Report! with { RenderedReportText = "stale report" };
        var source = changeClaims ? draft with { ClaimsGoalComplete = true } : draft;
        var result = SlogsProgressReportPreparer.Recover(System.Text.Json.JsonSerializer.Serialize(original),
            System.Text.Json.JsonSerializer.Serialize(source));
        Assert.Equal(!changeClaims, result.Accepted);
        Assert.Contains("progress.display.mismatch", result.InitialFailureIds);
        if (changeClaims) { Assert.Null(result.Report); Assert.Contains("progress.recovery.scope.changed", result.FailureIds); }
        else { Assert.Contains("revalidate:accepted", result.Steps); Assert.True(SlogsProgressReportContract.Evaluate(result.Report!).Accepted); }
    }

    private static SlogsProgressReportDraft Draft() => new("progress", ["a", "b"],
        [new("a", 1, 2, "evidence:a", "confirmed"), new("b", 1, 8, "evidence:b", "confirmed")],
        [new("work", "작업 | 근거", ["a", "b"], "남은 작업")], [], "현재 단계", "다음 검증", false,
        "long-goal-report", "slogs-llm-wiki", false, null);

    [Fact]
    public void DerivesWeightedCountsAndEscapedDisplayFromOneSnapshot()
    {
        var result = SlogsProgressReportPreparer.Prepare(Draft());
        Assert.True(result.Accepted);
        Assert.Equal(20m, result.Report!.Overall!.Percentage);
        Assert.Contains("작업 &#124; 근거", result.Report.RenderedReportText);
        Assert.True(SlogsProgressReportContract.Evaluate(result.Report).Accepted);
    }

    [Fact]
    public void UnknownDenominatorPropagatesNullAndExplanationWithoutInventingZero()
    {
        var draft = Draft();
        draft = draft with { Evidence = [draft.Evidence[0], draft.Evidence[1] with
            { AuthoritativeTotal = null, EvidenceReason = "실데이터 범위 미확인" }] };
        var result = SlogsProgressReportPreparer.Prepare(draft);
        Assert.True(result.Accepted);
        Assert.Null(result.Report!.Overall!.Completed);
        Assert.Null(result.Report.Overall.Percentage);
        Assert.Equal("unknown", result.Report.PresentationGroups![0].Status);
        Assert.Contains("실데이터 범위 미확인", result.Report.RenderedReportText);
    }

    [Fact]
    public void UnverifiedStartRequiresNullCountsAndZeroDenominatorDoesNotInventPercentage()
    {
        var draft = Draft();
        var unknown = SlogsProgressReportPreparer.Prepare(draft with { Event = "start", Evidence =
            draft.Evidence.Select(axis => axis with { AuthoritativeCompleted = null, AuthoritativeTotal = null,
                EvidenceState = "unverified", EvidenceReason = "아직 원장 조회 전" }).ToArray() });
        Assert.True(unknown.Accepted);
        var zero = SlogsProgressReportPreparer.Prepare(draft with { Evidence =
            draft.Evidence.Select(axis => axis with { AuthoritativeCompleted = 0, AuthoritativeTotal = 0 }).ToArray() });
        Assert.True(zero.Accepted);
        Assert.Null(zero.Report!.Overall!.Percentage);
    }

    [Fact]
    public void PreviousSevenErrorCombinationRemainsRejectedRatherThanSilentlyRepaired()
    {
        var draft = Draft();
        draft = draft with { Evidence = draft.Evidence.Select(axis => axis with { AuthoritativeCompleted = 0 }).ToArray() };
        var valid = SlogsProgressReportPreparer.Prepare(draft).Report!;
        var invalid = valid with { Axes = valid.Axes.Select(axis => axis with { EvidenceState = "unknown" }).ToArray() };
        Assert.Equal(new[] { "progress.display.mismatch", "progress.evidence.state.invalid", "progress.group.estimated",
            "progress.group.reason.missing", "progress.group.status.invalid", "progress.overall.estimated", "progress.overall.reason.missing" },
            SlogsProgressReportContract.Evaluate(invalid with { RenderedReportText = "보고 중" }).FailureIds);
    }

    [Theory]
    [InlineData("invalid-state")]
    [InlineData("completion")]
    [InlineData("authority")]
    [InlineData("coverage")]
    [InlineData("missing-reason")]
    public void InvalidSourceOrExpandedClaimsReturnNoPublishableReport(string scenario)
    {
        var draft = Draft();
        draft = scenario switch
        {
            "invalid-state" => draft with { Evidence = draft.Evidence.Select(axis => axis with { EvidenceState = "unknown", EvidenceReason = "미확인" }).ToArray() },
            "completion" => draft with { ClaimsGoalComplete = true },
            "authority" => draft with { ActualPolicyAuthority = "codex-hook" },
            "coverage" => draft with { Groups = [new("work", "작업", ["a"], "다음 검증")] },
            _ => draft with { Evidence = [draft.Evidence[0], draft.Evidence[1] with { AuthoritativeTotal = null }] }
        };
        var result = SlogsProgressReportPreparer.Prepare(draft);
        Assert.False(result.Accepted);
        Assert.NotEmpty(result.FailureIds);
        Assert.Null(result.Report);
    }
}
