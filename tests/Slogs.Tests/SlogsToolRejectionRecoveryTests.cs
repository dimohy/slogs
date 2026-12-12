using System.Text.Json;
using System.Text.Json.Nodes;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class SlogsToolRejectionRecoveryTests
{
    private static JsonObject Fixture()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Slogs.slnx"))) root = root.Parent!;
        return JsonNode.Parse(File.ReadAllText(Path.Combine(root.FullName, "tests/Fixtures/slogs-tool-rejection-recovery.v1.json")))!.AsObject();
    }

    [Fact]
    public void Frozen_cases_match_Agentic_Shaping_recovery_decisions()
    {
        var fixture = Fixture();
        foreach (var item in fixture["cases"]!.AsArray())
        {
            var report = fixture["base"]!.DeepClone().AsObject();
            foreach (var patch in item!["patch"]!.AsObject()) report[patch.Key] = patch.Value?.DeepClone();
            using var document = JsonDocument.Parse(report.ToJsonString());
            Assert.Equal(item["expectedCode"]!.GetValue<string>(), SlogsToolRejectionRecoveryContract.Evaluate(document.RootElement));
        }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Invalid_input_is_rejected_without_execution(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Equal("RECOVERY_REPORT_INVALID", SlogsToolRejectionRecoveryContract.Evaluate(document.RootElement));
    }
}
