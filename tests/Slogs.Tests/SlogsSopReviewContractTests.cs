using System.Text.Json;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class SlogsSopReviewContractTests
{
    [Fact]
    public void Frozen_normal_previous_failure_and_bypass_cases_match_agentic_shaping()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Slogs.slnx"))) root = root.Parent!;
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "tests/Fixtures/slogs-sop-review.v1.json")));
        foreach (var c in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            var actual = SlogsSopReviewContract.EvaluateJson(c.GetProperty("report").GetRawText());
            var expected = c.GetProperty("expected");
            Assert.Equal(expected.GetProperty("allowed").GetBoolean(), actual.Allowed);
            Assert.Equal(expected.GetProperty("code").GetString(), actual.Code);
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("not-json")]
    public void Invalid_or_fabricated_completion_is_rejected(string input)
        => Assert.False(SlogsSopReviewContract.EvaluateJson(input).Allowed);

    [Fact]
    public void Result_and_policies_never_promote_record_checks_to_quality_certification()
    {
        var text = SlogsSopReviewContract.Serialize(new(true, "AS-SOP-001-RECORD-VALID"));
        using var doc = JsonDocument.Parse(text);
        Assert.False(doc.RootElement.GetProperty("semanticQualityCertified").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("agentReadingProven").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("allAgentsAutomaticallyEnforced").GetBoolean());
        Assert.Contains("AS-SOP-001", SlogsMcpPolicyPrompt.BuildKoreanMarkdown());
        Assert.Contains("AS-SOP-001", SlogsMcpPolicyPrompt.BuildEnglishMarkdown());
    }
}
