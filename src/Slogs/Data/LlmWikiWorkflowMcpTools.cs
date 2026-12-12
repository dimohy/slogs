using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol.Server;

namespace Slogs.Data;

public sealed partial class LlmWikiMcpTools
{
    [McpServerTool(Name = "llm_wiki_workflow_catalog", ReadOnly = true)]
    [Description("Read task-specific workflow choices for AS-WF-001. Select by task kind and preserve required stages/order. Before writing another script, use run-workflow.mjs --find TERM PROJECT and inspect existing commands. For system-change, use --focus during edits, then --resume once for final checks.")]
    public Task<string> WorkflowCatalog()
    {
        var user = RequireUser();
        return RecordAuditAndReturnAsync(user, "llm_wiki_workflow_catalog", "workflow catalog",
            TimeSpan.Zero, SlogsWorkflowContract.CatalogJson, resultCount: 1);
    }

    [McpServerTool(Name = "llm_wiki_prepare_workflow", ReadOnly = true)]
    [Description("Validate a selected workflow and actual runner records; render the concrete task from plan.task.summary before the workflow category and current-stage table. Use the user's language and name the action and target; a category such as simple-task is not a task summary. Show renderedWorkflowText unchanged when accepted. Missing or failed verification blocks completion. Run real actions/checks using AgenticShaping scripts/run-workflow.mjs; this server cannot execute or certify remote local commands and does not intercept all hosts.")]
    public async Task<string> PrepareWorkflowAsync(
        [Description("Exact UTF-8 plan JSON used by AS-WF-001 runner: schemaVersion=1, runId, task{kind,summary}, workflowId, selectionReason, scopeAuthorized=true, omittedStages[{id,reason}], stages[{id,inputs,actions,checks[{id,command}],repairs,maxAttempts,maxDurationMs}]. Command is executable/args/cwd/label/timeoutMs. Put scope=full checks once in verify. Only deterministic checks with complete dependencies may specify reuse:{inputs,environment} (files in addition to stage inputs, environment names only). Never include secrets.")] string planJson,
        [Description("Optional exact durable runner state JSON. Without it only a selected plan is displayed; no stage is complete. Server checks submitted records, not their remote execution authenticity.")] string? stateJson = null,
        [Description("Optional exact previously displayed table to detect a mismatch with real state. Usually omitted so the server renders it.")] string? displayedText = null)
    {
        var user = RequireUser();
        if (planJson.Length > 250_000 || stateJson?.Length > 500_000 || displayedText?.Length > 50_000)
            throw new ArgumentException("WORKFLOW_REPORT_TOO_LARGE");
        var watch = Stopwatch.StartNew();
        var result = SlogsWorkflowContract.Prepare(planJson, stateJson, displayedText);
        return await RecordPolicyValidationAsync(user, "llm_wiki_prepare_workflow", "selected workflow and execution-state display",
            watch.Elapsed, SlogsWorkflowContract.Serialize(result), result.Accepted);
    }
}
