using System.Security.Cryptography;
using System.Text.Json;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class SlogsProgressReportContractTests
{
    [Fact]
    public void OverallCannotAverageAxesOrEstimateAnUnknownDenominator()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(FixturePath("json")));
        var report = JsonSerializer.Deserialize<SlogsProgressReportInput>(fixture.RootElement.GetProperty("cases")[0].GetProperty("report").GetRawText(),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var axes = new[] { report.Axes[0] with { Completed = 1, Total = 2, Percentage = 50, AuthoritativeCompleted = 1, AuthoritativeTotal = 2 },
            report.Axes[1] with { Completed = 1, Total = 8, Percentage = 12.5m, AuthoritativeCompleted = 1, AuthoritativeTotal = 8 } };
        report = report with { Axes = axes, Overall = new(2, 10, 20) };
        report = WithGroups(report);
        report = report with { RenderedReportText = SlogsProgressReportContract.RenderReport(report) };
        Assert.True(SlogsProgressReportContract.Evaluate(report).Accepted);
        report = report with { Overall = new(2, 10, 31.25m) };
        Assert.Contains("progress.overall.mismatch", SlogsProgressReportContract.Evaluate(report).FailureIds);
        report = report with { Axes = [axes[0], axes[1] with { Total = null, AuthoritativeTotal = null, Percentage = null }] };
        Assert.Contains("progress.overall.estimated", SlogsProgressReportContract.Evaluate(report).FailureIds);
        report = report with { Overall = new(null, null, null, "second axis denominator not fixed") };
        report = WithGroups(report);
        report = report with { RenderedReportText = SlogsProgressReportContract.RenderReport(report) };
        Assert.True(SlogsProgressReportContract.Evaluate(report).Accepted);
        report = report with { Overall = new(null, null, null) };
        Assert.Contains("progress.overall.reason.missing", SlogsProgressReportContract.Evaluate(report).FailureIds);
    }
    private static SlogsProgressReportInput WithGroups(SlogsProgressReportInput report)
    {
        var known = report.Axes.All(a => a.Completed is not null && a.Total is not null && a.EvidenceState == "confirmed");
        long? completed = known ? report.Axes.Sum(a => (long)a.Completed!.Value) : null;
        long? total = known ? report.Axes.Sum(a => (long)a.Total!.Value) : null;
        return report with { PresentationGroups = [new("work", "작업", report.Axes.Select(a => a.Id).ToArray(),
            known ? (completed == total ? "completed" : "in-progress") : "unknown", completed, total,
            total > 0 ? decimal.Round(100m * completed!.Value / total.Value, 2, MidpointRounding.AwayFromZero) : null,
            "다음 검증", known ? null : "분모 또는 근거 미확인")] };
    }

    private static string FixturePath(string extension) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "slogs-progress-report-policy.v2." + extension);

    [Fact]
    public void FrozenBehaviorCasesEvaluateActualReportBodies()
    {
        var bytes = File.ReadAllBytes(FixturePath("json"));
        Assert.Equal(File.ReadAllText(FixturePath("sha256")).Trim(), Convert.ToHexString(SHA256.HashData(bytes)));
        using var fixture = JsonDocument.Parse(bytes);
        Assert.Equal(SlogsProgressReportContract.PolicyId, fixture.RootElement.GetProperty("policyId").GetString());
        Assert.Equal(SlogsProgressReportContract.PercentageDecimalPlaces, fixture.RootElement.GetProperty("percentageDecimalPlaces").GetInt32());
        var cases = fixture.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        Assert.True(cases.Length >= 22);
        foreach (var testCase in cases)
        {
            var result = SlogsProgressReportContract.EvaluateJson(testCase.GetProperty("report").GetRawText());
            var expected = testCase.GetProperty("expectedFailureIds").EnumerateArray().Select(item => item.GetString()).Order(StringComparer.Ordinal).ToArray();
            Assert.True(expected.SequenceEqual(result.FailureIds), $"{testCase.GetProperty("id").GetString()}: expected [{string.Join(",", expected)}], actual [{string.Join(",", result.FailureIds)}]");
            Assert.Equal(expected.Length == 0, result.Accepted);
        }
    }

    [Fact]
    public void CanonicalMarkdownContractIsValidatedAsStructuredJson()
    {
        var contract = SlogsProgressReportContract.BuildPolicyContractMarkdown();
        Assert.Empty(SlogsProgressReportContract.ValidateMarkdown(contract));
        Assert.Equal(["progress.policy.contract.missing"], SlogsProgressReportContract.ValidateMarkdown("Report progress clearly."));
        Assert.Equal(["progress.policy.contract.duplicate"], SlogsProgressReportContract.ValidateMarkdown(contract + "\n" + contract));
        Assert.Equal(["progress.policy.authority.invalid"], SlogsProgressReportContract.ValidateMarkdown(contract.Replace("\"authority\": \"slogs-llm-wiki\"", "\"authority\": \"codex-hook\"")));
        Assert.Equal(["progress.policy.obligations.invalid"], SlogsProgressReportContract.ValidateMarkdown(contract.Replace("\"all-goal-axes\", ", "")));
        Assert.Equal(["progress.policy.schema.invalid"], SlogsProgressReportContract.ValidateMarkdown(contract.Replace("\"schemaVersion\": 2", "\"schemaVersion\": \"one\"")));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{broken}")]
    public void InvalidReportJsonReturnsSpecificFailure(string json)
    {
        var result = SlogsProgressReportContract.EvaluateJson(json);
        Assert.False(result.Accepted);
        Assert.Equal(["progress.report.invalid"], result.FailureIds);
    }

    [Fact]
    public void AllReportingEventsUseSameIndependentAxesContract()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(FixturePath("json")));
        var validJson = fixture.RootElement.GetProperty("cases")[0].GetProperty("report").GetRawText();
        foreach (var reportEvent in SlogsProgressReportContract.ReportEvents)
        {
            var json = validJson.Replace("\"event\": \"progress\"", $"\"event\": \"{reportEvent}\"");
            Assert.True(SlogsProgressReportContract.EvaluateJson(json).Accepted);
        }
        var missing = validJson.Replace("\"completed\": 15,", "");
        Assert.Contains("progress.counts.missing", SlogsProgressReportContract.EvaluateJson(missing).FailureIds);
        var projectReport = validJson.Replace("\"requestedScope\": \"slogs-llm-wiki-policy\"", "\"requestedScope\": \"long-goal-report\"");
        Assert.True(SlogsProgressReportContract.EvaluateJson(projectReport).Accepted);
    }

    [Fact]
    public void RenderedBlockUsesActualCountsAndCannotBeReplacedByStatusProse()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(FixturePath("json")));
        var cases = fixture.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        var normal = cases.Single(item => item.GetProperty("id").GetString() == "normal").GetProperty("report");
        var rendered = SlogsProgressReportContract.RenderReportJson(normal.GetRawText());
        Assert.Equal(normal.GetProperty("renderedReportText").GetString(), rendered);
        foreach (var id in new[] { "structured-valid-but-display-missing", "previous-prose-only-report", "display-counts-mismatch" })
        {
            var report = cases.Single(item => item.GetProperty("id").GetString() == id).GetProperty("report");
            Assert.False(SlogsProgressReportContract.EvaluateJson(report.GetRawText()).Accepted);
        }
    }
}
