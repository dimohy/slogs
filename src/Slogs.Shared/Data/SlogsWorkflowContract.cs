using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Slogs.Data;

public sealed record SlogsWorkflowDecision(bool Accepted, string[] FailureIds, string? RenderedWorkflowText,
    string? WorkflowId, string? CurrentStageId, bool Complete);

/// <summary>Validate selected workflow and submitted execution records; never certify remote processes.</summary>
public static class SlogsWorkflowContract
{
    public static string CatalogJson
    {
        get
        {
            using var stream = typeof(SlogsWorkflowContract).Assembly.GetManifestResourceStream("Slogs.WorkflowCatalog")
                ?? throw new InvalidOperationException("WORKFLOW_CATALOG_MISSING");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }

    public static SlogsWorkflowDecision Prepare(string planJson, string? stateJson = null, string? displayedText = null)
    {
        try
        {
            using var catalog = JsonDocument.Parse(CatalogJson);
            using var planDocument = JsonDocument.Parse(planJson);
            var p = planDocument.RootElement;
            if (p.GetProperty("schemaVersion").GetInt32() != 1 || !p.GetProperty("scopeAuthorized").GetBoolean()
                || !Text(p, "runId") || !Text(p, "selectionReason") || !Text(p.GetProperty("task"), "summary")) return Fail("workflow-plan-invalid");
            var workflow = catalog.RootElement.GetProperty("workflows").EnumerateArray()
                .FirstOrDefault(x => Value(x, "id") == Value(p, "workflowId"));
            if (workflow.ValueKind == JsonValueKind.Undefined || !workflow.GetProperty("kinds").EnumerateArray()
                .Any(x => x.GetString() == Value(p.GetProperty("task"), "kind"))) return Fail("workflow-kind-mismatch");
            var summary = Value(p.GetProperty("task"), "summary");
            if (catalog.RootElement.GetProperty("workflows").EnumerateArray().Any(x =>
                new[] { Value(x, "id"), Value(x, "label") }.Concat(x.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()))
                    .Any(category => string.Equals(category, summary.Trim(), StringComparison.OrdinalIgnoreCase))))
                return Fail("workflow-task-summary-required");
            var definitions = workflow.GetProperty("stages").EnumerateArray().ToArray();
            var stages = p.GetProperty("stages").EnumerateArray().ToArray();
            var ids = stages.Select(x => Value(x, "id")).ToArray();
            if (ids.Distinct().Count() != ids.Length) return Fail("workflow-stage-duplicate");
            if (definitions.Any(x => x.GetProperty("required").GetBoolean() && !ids.Contains(Value(x, "id")))) return Fail("workflow-required-stage-missing");
            if (!ids.SequenceEqual(definitions.Where(x => ids.Contains(Value(x, "id"))).Select(x => Value(x, "id")))) return Fail("workflow-stage-order");
            var omissions = p.GetProperty("omittedStages").EnumerateArray().ToArray();
            var omitted = definitions.Where(x => !ids.Contains(Value(x, "id"))).ToArray();
            if (omissions.Length != omitted.Length || omitted.Any(x => !omissions.Any(o => Value(o, "id") == Value(x, "id") && Text(o, "reason"))))
                return Fail("workflow-omission-unexplained");
            var seenChecks = new Dictionary<string, string>();
            foreach (var stage in stages)
            {
                var checks = stage.GetProperty("checks").EnumerateArray().ToArray();
                var attempts = stage.GetProperty("maxAttempts").GetInt32();
                var duration = stage.GetProperty("maxDurationMs").GetInt32();
                if (stage.GetProperty("inputs").GetArrayLength() == 0 || stage.GetProperty("inputs").EnumerateArray().Any(x => string.IsNullOrWhiteSpace(x.GetString()))
                    || checks.Length == 0 || checks.Any(x => !Text(x, "id")) || checks.Select(x => Value(x, "id")).Distinct().Count() != checks.Length
                    || attempts is < 1 or > 5 || duration is < 100 or > 3_600_000) return Fail("workflow-stage-contract");
                foreach (var command in stage.GetProperty("actions").EnumerateArray().Concat(checks.Select(x => x.GetProperty("command")))
                    .Concat(stage.GetProperty("repairs").EnumerateArray()))
                    if (!Text(command, "executable") || !Text(command, "cwd") || !Text(command, "label")
                        || command.GetProperty("args").ValueKind != JsonValueKind.Array || command.GetProperty("args").EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)
                        || command.GetProperty("timeoutMs").GetInt32() < 10 || command.GetProperty("timeoutMs").GetInt32() > duration)
                        return Fail("workflow-command-contract");
                foreach (var check in checks)
                {
                    var scope = Value(check, "scope");
                    if (check.TryGetProperty("scope", out _) && scope is not ("focused" or "full"))
                        return Fail("workflow-check-scope");
                    if (scope == "full" && Value(stage, "id") != "verify") return Fail("workflow-full-check-stage");
                    var command = check.GetProperty("command");
                    var key = string.Join('\0', new[] { Value(command, "executable"), Value(command, "cwd") }
                        .Concat(command.GetProperty("args").EnumerateArray().Select(x => x.GetString()!)));
                    if (seenChecks.TryGetValue(key, out var prior) && (scope == "full" || prior == "full"))
                        return Fail("workflow-duplicate-full-check");
                    seenChecks[key] = scope;
                    if (check.TryGetProperty("reuse", out var reuse) &&
                        (reuse.ValueKind != JsonValueKind.Object || !reuse.TryGetProperty("inputs", out var inputs)
                         || inputs.ValueKind != JsonValueKind.Array || inputs.GetArrayLength() == 0
                         || inputs.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(x.GetString()))
                         || !reuse.TryGetProperty("environment", out var env) || env.ValueKind != JsonValueKind.Array
                         || env.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(x.GetString()) || x.GetString()!.Contains('='))))
                        return Fail("workflow-reuse-dependencies");
                }
            }

            var labels = ids.Select(id => Value(definitions.Single(x => Value(x, "id") == id), "label")).ToArray();
            var statuses = ids.Select(_ => "pending").ToArray();
            var notes = ids.Select(_ => "실행 전").ToArray();
            if (!string.IsNullOrWhiteSpace(stateJson))
            {
                using var stateDocument = JsonDocument.Parse(stateJson);
                var s = stateDocument.RootElement;
                if (Value(s, "contractId") != "AS-WF-001" || Value(s, "planSha256") != Hash(planJson)
                    || Value(s, "catalogSha256") != Hash(CatalogJson) || Value(s, "runId") != Value(p, "runId")
                    || Value(s, "workflowId") != Value(workflow, "id") || Value(s, "workflowVersion") != Value(catalog.RootElement, "version")
                    || Value(s, "workflowLabel") != Value(workflow, "label") || Value(s, "taskKind") != Value(p.GetProperty("task"), "kind")
                    || Value(s, "selectionReason") != Value(p, "selectionReason") || !s.GetProperty("scopePreserved").GetBoolean()) return Fail("workflow-state-binding");
                var rows = s.GetProperty("stages").EnumerateArray().ToArray();
                if (rows.Length != stages.Length) return Fail("workflow-state-coverage");
                var unfinished = false;
                for (var i = 0; i < rows.Length; i++)
                {
                    var row = rows[i]; statuses[i] = Value(row, "status"); notes[i] = Value(row, "note");
                    if (Value(row, "id") != ids[i] || Value(row, "label") != labels[i]) return Fail("workflow-state-coverage");
                    if (!new[] { "pending", "running", "verifying", "needs-rework", "retrying", "blocked", "cancelled", "completed" }.Contains(statuses[i]))
                        return Fail("workflow-state-status");
                    if (unfinished && statuses[i] != "pending") return Fail("workflow-stage-skip");
                    var attempts = row.GetProperty("attempts").EnumerateArray().ToArray();
                    if (attempts.Length > stages[i].GetProperty("maxAttempts").GetInt32()) return Fail("workflow-attempt-budget");
                    if (statuses[i] != "completed") { unfinished = true; continue; }
                    if (attempts.Length == 0 || Value(attempts[^1], "status") != "passed" || !Digest(Value(row, "inputSha256"))) return Fail("workflow-completion-unverified");
                    var last = attempts[^1];
                    if (Value(last, "verificationInputSha256") != Value(row, "inputSha256")) return Fail("workflow-stale-verification");
                    var actions = last.GetProperty("actions").EnumerateArray().ToArray();
                    var results = last.GetProperty("checks").EnumerateArray().ToArray();
                    var requiredChecks = stages[i].GetProperty("checks").EnumerateArray().ToArray();
                    if (actions.Length != stages[i].GetProperty("actions").GetArrayLength() || actions.Any(x => !Passed(x))
                        || results.Length != requiredChecks.Length || results.Where((x, j) => Value(x, "id") != Value(requiredChecks[j], "id") || !Passed(x)).Any())
                        return Fail("workflow-completion-unverified");
                    if (actions.Any(x => x.TryGetProperty("reusedFrom", out _)) ||
                        results.Where((x, j) => !ValidCheckSource(row, requiredChecks[j], x, j)).Any())
                        return Fail("workflow-reuse-unverified");
                }
                if ((Value(s, "status") == "completed") != statuses.All(x => x == "completed")
                    || s.TryGetProperty("activeCommand", out _) && statuses.All(x => x == "completed")) return Fail("workflow-completion-unverified");
            }
            var current = Array.FindIndex(statuses, x => x != "completed");
            var rendered = Render(summary, Value(workflow, "label"), Value(workflow, "id"), Value(catalog.RootElement, "version"), labels, statuses, notes);
            if (displayedText is not null && displayedText.Replace("\r\n", "\n", StringComparison.Ordinal) != rendered) return Fail("workflow-display-mismatch");
            return new(true, [], rendered, Value(workflow, "id"), current < 0 ? null : ids[current], current < 0);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        { return Fail("workflow-report-invalid"); }
    }

    public static string Serialize(SlogsWorkflowDecision result)
    {
        using var bytes = new MemoryStream();
        using (var w = new Utf8JsonWriter(bytes))
        {
            w.WriteStartObject(); w.WriteBoolean("accepted", result.Accepted); w.WriteStartArray("failureIds");
            foreach (var id in result.FailureIds) w.WriteStringValue(id); w.WriteEndArray();
            w.WriteString("renderedWorkflowText", result.RenderedWorkflowText); w.WriteString("workflowId", result.WorkflowId);
            w.WriteString("currentStageId", result.CurrentStageId); w.WriteBoolean("complete", result.Complete);
            w.WriteString("validationScope", "submitted-plan-and-execution-records");
            w.WriteBoolean("remoteExecutionAuthenticityCertified", false); w.WriteBoolean("allAgentsAutomaticallyEnforced", false); w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    // Only the runner can read local files. Here we require an actual earlier pass
    // of this check and the same input and execution evidence, never a reuse chain.
    private static bool ValidCheckSource(JsonElement row, JsonElement check, JsonElement result, int index)
    {
        var eligible = check.TryGetProperty("reuse", out _);
        if (eligible && !Digest(Value(result, "checkSha256"))) return false;
        if (!result.TryGetProperty("reusedFrom", out var reference)) return true;
        if (!eligible || !reference.GetProperty("generation").TryGetInt32(out var generation)
            || !reference.GetProperty("attempt").TryGetInt32(out var number) || generation < 0 || number < 1) return false;
        var current = row.TryGetProperty("history", out var history) ? history.GetArrayLength() : 0;
        if (generation > current) return false;
        var attempts = (generation == current ? row : history[generation]).GetProperty("attempts");
        if (number > attempts.GetArrayLength() || generation == current && number == attempts.GetArrayLength()) return false;
        var attempt = attempts[number - 1];
        if (attempt.GetProperty("number").GetInt32() != number || Value(attempt, "status") is not ("failed" or "passed")) return false;
        var sourceChecks = attempt.GetProperty("checks");
        if (index >= sourceChecks.GetArrayLength()) return false;
        var source = sourceChecks[index];
        return Passed(source) && !source.TryGetProperty("reusedFrom", out _) &&
            Text(source, "stdoutPath") && Text(source, "stderrPath") &&
            new[] { "id", "checkSha256", "executableSha256", "stdoutSha256", "stderrSha256",
                "stdoutPath", "stderrPath", "startedUtc", "finishedUtc" }.All(key => Value(result, key) == Value(source, key));
    }

    private static string Render(string summary, string label, string id, string version, string[] labels, string[] statuses, string[] notes)
    {
        var current = Array.FindIndex(statuses, x => x != "completed");
        var b = new StringBuilder($"작업: {Cell(summary)}\n워크플로우: {Cell(label)} ({id}@{version})\n현재 단계: ");
        b.Append(current < 0 ? "전체 단계 검증 완료" : $"{current + 1}/{labels.Length} {Cell(labels[current])}");
        b.Append("\n\n| 단계 | 상태 | 검증·다음 행동 |\n| --- | --- | --- |\n");
        for (var i = 0; i < labels.Length; i++)
        {
            if (i > 0) b.Append('\n');
            b.Append($"| {i + 1}. {Cell(labels[i])} | {StatusLabel(statuses[i])} | {Cell(notes[i])} |");
        }
        return b.ToString();
    }
    private static string StatusLabel(string value) => value switch { "pending" => "대기", "running" => "실행 중", "verifying" => "검증 중",
        "needs-rework" => "수정 필요", "retrying" => "수정·재검증", "blocked" => "중단", "cancelled" => "취소", "completed" => "검증 완료", _ => value };
    private static string Cell(string value) => value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ');
    private static bool Passed(JsonElement value) => Value(value, "status") == "passed" && value.GetProperty("exitCode").GetInt32() == 0
        && Digest(Value(value, "stdoutSha256")) && Digest(Value(value, "stderrSha256")) && Digest(Value(value, "executableSha256"))
        && DateTimeOffset.TryParse(Value(value, "startedUtc"), out var start) && DateTimeOffset.TryParse(Value(value, "finishedUtc"), out var end) && end >= start;
    private static bool Digest(string value) => value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static bool Text(JsonElement value, string key) => !string.IsNullOrWhiteSpace(Value(value, key));
    private static string Value(JsonElement value, string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString()! : "";
    private static SlogsWorkflowDecision Fail(string code) => new(false, [code], null, null, null, false);
}
