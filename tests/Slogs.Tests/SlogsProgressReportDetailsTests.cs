using System.Text.Json;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class SlogsProgressReportDetailsTests
{
    private static readonly DateTimeOffset Observed = DateTimeOffset.Parse("2026-12-31T15:30:00Z");
    private static SlogsProgressReportDraft Draft() => new("progress", ["migration", "delivery"],
        [new("migration", 4, 5, "ledger:migration", "confirmed"), new("delivery", 1, 2, "ledger:delivery", "confirmed")],
        [new("analysis", "분석", ["migration"], "원본 의미 보완"), new("release", "화면", ["delivery"], "최종 확인")],
        [], "현재 화면 검사", "원본 근거 확인", false, "long-goal-report", "slogs-llm-wiki", false, null)
    {
        Details = new("완료 기준", "비율은 완료 기준의 개수를 나타냅니다.",
            [new("analysis", "partial", "두 언어 예제 확인; 원본 전체 비교 진행 중", "evidence:analysis", Observed),
             new("release", "running", "현재 화면 조합 검사", "evidence:browser", Observed)],
            [new("browser", "새 화면 확인", "조합", "running", "두 언어·두 테마·두 크기",
                new("browser", 3, 8, "current:browser", "confirmed"), Observed,
                new("browser", 1, 8, "previous:browser", "confirmed"))],
            [new("실제 DB·모델 연결을 확인했습니다.", "evidence:integration")])
    };

    [Fact]
    public void NewPreparationRejectsCoarseOnlyInputWhileArchivedReportsRemainValid()
    {
        var legacy = Draft() with { Details = null };
        var archived = SlogsProgressReportPreparer.Prepare(legacy).Report!;
        Assert.True(SlogsProgressReportContract.Evaluate(archived).Accepted);
        var fresh = SlogsProgressReportPreparer.PrepareJson(JsonSerializer.Serialize(legacy));
        Assert.False(fresh.Accepted);
        Assert.Contains("progress.details.missing", fresh.FailureIds);
        Assert.Null(fresh.Report);
    }

    [Fact]
    public void IndependentWorkAndDeltaNeverChangeOverallMilestoneCounts()
    {
        var result = SlogsProgressReportPreparer.PrepareJson(JsonSerializer.Serialize(Draft()));
        Assert.True(result.Accepted);
        Assert.Equal(5, result.Report!.Overall!.Completed);
        Assert.Equal(7, result.Report.Overall.Total);
        Assert.Equal(71.43m, result.Report.Overall.Percentage);
        var work = Assert.Single(result.Report.Details!.CurrentWork);
        Assert.Equal(37.50m, work.Percentage);
        Assert.Equal(2, work.CompletedDelta);
        Assert.Contains("+2 조합", result.Report.RenderedReportText);
        Assert.Contains("일부 확인", result.Report.RenderedReportText);
        Assert.Contains("원본 전체 비교 진행 중", result.Report.RenderedReportText);
        Assert.Contains("01-01 00:30 KST", result.Report.RenderedReportText);
        Assert.DoesNotContain(" UTC", result.Report.RenderedReportText);
    }

    [Theory]
    [InlineData("missing-group")]
    [InlineData("duplicate-group")]
    [InlineData("bad-status")]
    [InlineData("bad-count")]
    [InlineData("estimated")]
    [InlineData("foreign-previous")]
    [InlineData("denominator")]
    [InlineData("false-completion")]
    [InlineData("hidden-failure")]
    public void InvalidDetailedClaimsReturnNoReport(string scenario)
    {
        var draft = Draft(); var details = draft.Details!; var work = details.CurrentWork[0];
        details = scenario switch
        {
            "missing-group" => details with { Groups = [details.Groups[0]] },
            "duplicate-group" => details with { Groups = [details.Groups[0], details.Groups[0]] },
            "bad-status" => details with { Groups = [details.Groups[0] with { Status = "done-ish" }, details.Groups[1]] },
            "bad-count" => details with { CurrentWork = [work with { Evidence = work.Evidence with { AuthoritativeCompleted = 9 } }] },
            "estimated" => details with { CurrentWork = [work with { Evidence = work.Evidence with { EvidenceState = "unverified", EvidenceReason = "未確認" } }] },
            "foreign-previous" => details with { CurrentWork = [work with { PreviousEvidence = work.PreviousEvidence! with { Id = "other" } }] },
            "denominator" => details with { CurrentWork = [work with { Evidence = work.Evidence with { AuthoritativeTotal = 10 } }] },
            "false-completion" => details with { CurrentWork = [work with { Status = "completed" }] },
            _ => details with { CurrentWork = [work with { Status = "failed" }] }
        };
        var result = SlogsProgressReportPreparer.Prepare(draft with { Details = details });
        Assert.False(result.Accepted); Assert.Null(result.Report); Assert.NotEmpty(result.FailureIds);
    }

    [Fact]
    public void UnknownWorkHasNoInventedCountsOrPercentages()
    {
        var draft = Draft(); var details = draft.Details!;
        var work = details.CurrentWork[0] with { Status = "unverified", Evidence = new("browser", null, null,
            "unread:browser", "unverified", "현재 실행 기록을 아직 읽지 못했습니다."), PreviousEvidence = null };
        var result = SlogsProgressReportPreparer.Prepare(draft with { Details = details with { CurrentWork = [work] } });
        Assert.True(result.Accepted); Assert.Null(work.Percentage); Assert.Null(work.CompletedDelta);
        Assert.Contains("현재 실행 기록을 아직 읽지 못했습니다.", result.Report!.RenderedReportText);
    }

    [Fact]
    public void ExplainedDenominatorChangeDoesNotInventComparableDelta()
    {
        var draft = Draft(); var details = draft.Details!;
        var work = details.CurrentWork[0] with { Evidence = details.CurrentWork[0].Evidence with { AuthoritativeTotal = 10 }, DenominatorChangeReason = "추가 화면 두 개가 요청됐습니다." };
        var result = SlogsProgressReportPreparer.Prepare(draft with { Details = details with { CurrentWork = [work] } });
        Assert.True(result.Accepted); Assert.Null(work.CompletedDelta);
        Assert.Contains("전체 8→10", result.Report!.RenderedReportText);
    }

    [Fact]
    public void RepairPreservesCurrentWorkAndRejectsItsRemoval()
    {
        var draft = Draft(); var report = SlogsProgressReportPreparer.Prepare(draft).Report! with { RenderedReportText = "stale" };
        var corrected = SlogsProgressReportPreparer.RecoverFromSuppliedEvidence(JsonSerializer.Serialize(report));
        Assert.True(corrected.Accepted); Assert.NotNull(corrected.Report!.Details);
        var changed = draft with { Details = draft.Details! with { CurrentWork = [] } };
        var rejected = SlogsProgressReportPreparer.Recover(JsonSerializer.Serialize(report), JsonSerializer.Serialize(changed));
        Assert.False(rejected.Accepted); Assert.Contains("progress.recovery.details.scope.changed", rejected.FailureIds);
    }
}
