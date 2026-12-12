using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol.Server;

namespace Slogs.Data;

public sealed partial class LlmWikiMcpTools
{
    [McpServerTool(Name = "llm_wiki_validate_sop_review")]
    [Description("Validate AS-SOP-001 submitted source/revision snapshots, sentence review evidence, step order, known-pattern check scope and quality overclaims. Does not prove local files, execution authenticity, actual reading, semantic quality or host-wide enforcement. Never submit secrets.")]
    public async Task<string> ValidateSopReviewAsync(
        [Description("JSON schemaVersion=1, contractId=AS-SOP-001, sop{id,sha256}, artifact{beforeText,beforeSha256,afterText,afterSha256}, review{method=agent-close-reading,units[{index,before,after,decision=keep/revise,observation,sentences[{text,focus,observation}]}]}, mechanical{executed,exitCode,inputSha256,command,toolSha256,rulesSha256,stdoutSha256,stderrSha256,scope=known-patterns-only}, steps[{id=capture/review/check/verify,status=completed,evidenceSha256}], claims{semanticQualityCertified:false,independentReviewPerformed:false,allAgentsAutomaticallyEnforced:false}, scopePreserved:true. Source copies must not contain sensitive information.")] string reportJson)
    {
        var user = RequireUser();
        if (reportJson.Length > 250_000) throw new ArgumentException("SOP_REVIEW_REPORT_TOO_LARGE");
        var watch = Stopwatch.StartNew();
        var result = SlogsSopReviewContract.EvaluateJson(reportJson);
        return await RecordPolicyValidationAsync(user, "llm_wiki_validate_sop_review", "SOP review record validation",
            watch.Elapsed, SlogsSopReviewContract.Serialize(result), result.Allowed);
    }
}
