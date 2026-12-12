using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class SlogsWorkflowContractTests
{
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static JsonObject Plan() => JsonNode.Parse("""
        {"schemaVersion":1,"runId":"test-run","scopeAuthorized":true,"task":{"kind":"simple-task","summary":"small edit"},"workflowId":"simple-task","selectionReason":"small reversible task","omittedStages":[],"stages":[
        {"id":"act","inputs":["input.txt"],"actions":[],"checks":[{"id":"check","command":{"executable":"node","cwd":"/work","label":"verify","args":[],"timeoutMs":100}}],"repairs":[],"maxAttempts":3,"maxDurationMs":1000},
        {"id":"verify","inputs":["input.txt"],"actions":[],"checks":[{"id":"check","command":{"executable":"node","cwd":"/work","label":"verify","args":[],"timeoutMs":100}}],"repairs":[],"maxAttempts":3,"maxDurationMs":1000}]}
        """)!.AsObject();

    private static JsonObject State(string planJson)
    {
        var rows = new JsonArray();
        foreach (var (id, label) in new[] { ("act", "처리"), ("verify", "결과 확인") })
        {
            var check = new JsonObject { ["id"] = "check", ["status"] = "passed", ["exitCode"] = 0,
                ["stdoutSha256"] = new string('a', 64), ["stderrSha256"] = new string('b', 64), ["executableSha256"] = new string('c', 64),
                ["startedUtc"] = "2026-11-10T00:00:00Z", ["finishedUtc"] = "2026-11-10T00:00:01Z" };
            rows.Add(new JsonObject { ["id"] = id, ["label"] = label, ["status"] = "completed", ["note"] = "검증 1/1 통과",
                ["inputSha256"] = new string('d', 64), ["attempts"] = new JsonArray(new JsonObject { ["number"] = 1, ["status"] = "passed",
                    ["verificationInputSha256"] = new string('d', 64), ["actions"] = new JsonArray(), ["checks"] = new JsonArray(check) }) });
        }
        return new JsonObject { ["contractId"] = "AS-WF-001", ["runId"] = "test-run", ["planSha256"] = Hash(planJson),
            ["catalogSha256"] = Hash(SlogsWorkflowContract.CatalogJson), ["workflowId"] = "simple-task", ["workflowVersion"] = "2026.11.10.1",
            ["workflowLabel"] = "간단한 작업", ["taskKind"] = "simple-task", ["selectionReason"] = "small reversible task", ["scopePreserved"] = true,
            ["status"] = "completed", ["stages"] = rows };
    }

    [Fact]
    public void SelectedPlanDisplaysPendingStagesWithoutClaimingExecution()
    {
        var result = SlogsWorkflowContract.Prepare(Plan().ToJsonString());
        Assert.True(result.Accepted); Assert.False(result.Complete); Assert.Equal("act", result.CurrentStageId);
        Assert.Contains("현재 단계: 1/2 처리", result.RenderedWorkflowText);
        Assert.Contains("대기", result.RenderedWorkflowText);
        Assert.StartsWith("작업: small edit\n워크플로우: ", result.RenderedWorkflowText);
    }

    [Fact]
    public void CompletedRecordsProduceCanonicalDisplayAndPreserveLimits()
    {
        var p = Plan().ToJsonString(); var result = SlogsWorkflowContract.Prepare(p, State(p).ToJsonString());
        Assert.True(result.Accepted); Assert.True(result.Complete); Assert.Null(result.CurrentStageId);
        Assert.Contains("전체 단계 검증 완료", result.RenderedWorkflowText);
        Assert.True(SlogsWorkflowContract.Prepare(p, State(p).ToJsonString(), result.RenderedWorkflowText).Accepted);
        var serialized = SlogsWorkflowContract.Serialize(result);
        Assert.Contains("\"remoteExecutionAuthenticityCertified\":false", serialized);
        Assert.Contains("\"allAgentsAutomaticallyEnforced\":false", serialized);
    }

    [Theory]
    [InlineData("missing-stage", "workflow-required-stage-missing")]
    [InlineData("wrong-kind", "workflow-kind-mismatch")]
    [InlineData("no-check", "workflow-stage-contract")]
    [InlineData("no-scope", "workflow-plan-invalid")]
    [InlineData("unknown-step", "workflow-stage-order")]
    public void InvalidSelectionCannotLaunchOrComplete(string mutation, string failure)
    {
        var p = Plan();
        switch (mutation)
        {
            case "missing-stage": p["stages"]!.AsArray().RemoveAt(1); break;
            case "wrong-kind": p["task"]!["kind"] = "research"; break;
            case "no-check": p["stages"]![0]!["checks"] = new JsonArray(); break;
            case "no-scope": p["scopeAuthorized"] = false; break;
            case "unknown-step": p["stages"]!.AsArray().Add(p["stages"]![0]!.DeepClone()); p["stages"]![2]!["id"] = "other"; break;
        }
        Assert.Contains(failure, SlogsWorkflowContract.Prepare(p.ToJsonString()).FailureIds);
    }

    [Theory]
    [InlineData("failed-check", "workflow-completion-unverified")]
    [InlineData("no-check-record", "workflow-completion-unverified")]
    [InlineData("no-hash", "workflow-completion-unverified")]
    [InlineData("stale-input", "workflow-stale-verification")]
    [InlineData("skip", "workflow-stage-skip")]
    [InlineData("changed-label", "workflow-state-coverage")]
    [InlineData("changed-plan-hash", "workflow-state-binding")]
    [InlineData("budget", "workflow-attempt-budget")]
    public void CompletionNeedsMatchingSuccessfulVerification(string mutation, string failure)
    {
        var p = Plan().ToJsonString(); var state = State(p); var first = state["stages"]![0]!;
        var last = first["attempts"]![0]!;
        switch (mutation)
        {
            case "failed-check": last["checks"]![0]!["exitCode"] = 1; break;
            case "no-check-record": last["checks"] = new JsonArray(); break;
            case "no-hash": last["checks"]![0]!["stdoutSha256"] = ""; break;
            case "stale-input": last["verificationInputSha256"] = new string('e', 64); break;
            case "skip": first["status"] = "pending"; break;
            case "changed-label": first["label"] = "완료라고 표시"; break;
            case "changed-plan-hash": state["planSha256"] = new string('f', 64); break;
            case "budget": for (var i = 0; i < 3; i++) first["attempts"]!.AsArray().Add(last.DeepClone()); break;
        }
        Assert.Contains(failure, SlogsWorkflowContract.Prepare(p, state.ToJsonString()).FailureIds);
    }

    [Fact]
    public void WorkflowReuseKeepsFullChecksInOnePlaceAndRequiresDependencies()
    {
        var plan = Plan();
        var first = plan["stages"]![0]!["checks"]![0]!.AsObject();
        var final = plan["stages"]![1]!["checks"]![0]!;
        first["scope"] = "full";
        Assert.Contains("workflow-full-check-stage", SlogsWorkflowContract.Prepare(plan.ToJsonString()).FailureIds);
        first["scope"] = "focused";
        final["scope"] = "full";
        Assert.Contains("workflow-duplicate-full-check", SlogsWorkflowContract.Prepare(plan.ToJsonString()).FailureIds);
        first["command"]!["args"] = new JsonArray("--test", "one.js");
        Assert.True(SlogsWorkflowContract.Prepare(plan.ToJsonString()).Accepted);
        foreach (var json in new[] { """{"inputs":["a"]}""", """{"inputs":[],"environment":[]}""",
                     """{"inputs":["a"],"environment":["K=V"]}""" })
        {
            first["reuse"] = JsonNode.Parse(json);
            Assert.Contains("workflow-reuse-dependencies", SlogsWorkflowContract.Prepare(plan.ToJsonString()).FailureIds);
        }
    }

    [Theory]
    [InlineData("earlier-pass")]
    [InlineData("previous-generation")]
    [InlineData("failed-check")]
    [InlineData("different-log")]
    [InlineData("changed-input")]
    [InlineData("self-reference")]
    [InlineData("chain")]
    [InlineData("undeclared")]
    [InlineData("missing-hash")]
    public void WorkflowReuseBindsPassToTheOriginalCheck(string scenario)
    {
        var plan = Plan();
        if (scenario != "undeclared")
            plan["stages"]![0]!["checks"]![0]!["reuse"] = JsonNode.Parse("""{"inputs":["test.mjs"],"environment":[]}""");
        var json = plan.ToJsonString();
        var state = State(json);
        var row = state["stages"]![0]!;
        var attempts = row["attempts"]!.AsArray();
        var first = attempts[0]!;
        var source = first["checks"]![0]!;
        source["checkSha256"] = Hash("unchanged inputs");
        source["stdoutPath"] = "test.stdout";
        source["stderrPath"] = "test.stderr";
        var retry = first.DeepClone();
        first["status"] = "failed";
        retry["number"] = 2;
        attempts.Add(retry);
        var result = retry["checks"]![0]!;
        result["reusedFrom"] = new JsonObject { ["generation"] = 0, ["attempt"] = 1 };
        switch (scenario)
        {
            case "previous-generation":
                attempts.RemoveAt(0);
                row["history"] = new JsonArray(new JsonObject { ["attempts"] = new JsonArray(first) });
                retry["number"] = 1;
                break;
            case "failed-check": source["exitCode"] = 1; break;
            case "different-log": result["stdoutPath"] = "unrelated.stdout"; break;
            case "changed-input": result["checkSha256"] = Hash("new input"); break;
            case "self-reference": result["reusedFrom"]!["attempt"] = 2; break;
            case "chain": source["reusedFrom"] = result["reusedFrom"]!.DeepClone(); break;
            case "missing-hash": result.AsObject().Remove("checkSha256"); break;
        }
        var decision = SlogsWorkflowContract.Prepare(json, state.ToJsonString());
        if (scenario is "earlier-pass" or "previous-generation") Assert.True(decision.Accepted && decision.Complete);
        else Assert.Contains("workflow-reuse-unverified", decision.FailureIds);
    }

    [Fact]
    public void ConcreteTaskTitleIsEscapedAndCannotBeOmittedOrReplaced()
    {
        var plan = Plan(); plan["task"]!["summary"] = "Sollang | 캐시\n정리";
        var p = plan.ToJsonString(); var result = SlogsWorkflowContract.Prepare(p);
        Assert.True(result.Accepted);
        Assert.StartsWith("작업: Sollang \\| 캐시 정리\n워크플로우: ", result.RenderedWorkflowText);
        var display = result.RenderedWorkflowText!;
        var withoutTitle = display[(display.IndexOf('\n') + 1)..];
        Assert.Contains("workflow-display-mismatch", SlogsWorkflowContract.Prepare(p, displayedText: withoutTitle).FailureIds);
        Assert.Contains("workflow-display-mismatch", SlogsWorkflowContract.Prepare(p,
            displayedText: display.Replace("캐시", "다른 작업")).FailureIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("간단한 작업")]
    [InlineData("simple-task")]
    [InlineData("시스템 개선")]
    public void EmptyOrCategoryOnlySummaryCannotPrepare(string summary)
    {
        var plan = Plan(); plan["task"]!["summary"] = summary;
        Assert.False(SlogsWorkflowContract.Prepare(plan.ToJsonString()).Accepted);
    }

    [Fact]
    public void DisplayCannotInventACompletedStage()
    {
        var p = Plan().ToJsonString(); var state = State(p).ToJsonString();
        Assert.Contains("workflow-display-mismatch", SlogsWorkflowContract.Prepare(p, state, "모두 완료").FailureIds);
    }
}
