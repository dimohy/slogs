using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class SlogsPolicyDocumentTests
{
    [Theory]
    [InlineData("ko", "모든 프로젝트·세션", "직접 읽고", "인용문·코드·API", "실패·미확인")]
    [InlineData("en", "All projects/sessions", "review Korean", "quotes, code/API", "failures and unknowns")]
    public void NaturalKoreanIsMandatoryAcrossSessionsAndPreservesFacts(
        string language, string scope, string review, string protectedText, string factualState)
    {
        var policy = SlogsPolicyDocuments.BuildCore(language);
        Assert.Contains("AS-KO-001", policy);
        Assert.Contains(scope, policy);
        Assert.Contains(review, policy);
        Assert.Contains(protectedText, policy);
        Assert.Contains(factualState, policy);
    }

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    public void SessionPolicyResolvesEveryTriggeredProcedureAndPreservesReportContract(string language)
    {
        var policy = SlogsPolicyDocuments.BuildCore(language);
        Assert.Empty(SlogsProgressReportContract.ValidateMarkdown(policy));
        Assert.DoesNotContain("{{", policy);
        foreach (var id in SlogsPolicyDocuments.DocumentIds)
        {
            Assert.Contains(id, policy, StringComparison.Ordinal);
            Assert.NotEmpty(SlogsPolicyDocuments.Read(id, language));
        }
        foreach (var contract in new[] { "MS-SELECT-001", "RA-DIAG-001", "MC-COMP-001", "AS-SOP-001", "AS-US-001", "AS-DC-001", "AS-AV-001", "AS-BR-001", "WT-TPL-001", "PR-APPLY-001" })
            Assert.Contains(contract, policy, StringComparison.Ordinal);
        Assert.InRange(policy.Length, 1, language == "ko" ? 8_000 : 11_500);
        Assert.Contains("AS-WF-001", policy);
    }

    [Fact]
    public void WorkflowDisplaysIdentifyTheBoundTaskInBothPolicyLanguages()
    {
        foreach (var language in new[] { "ko", "en" })
        {
            var procedure = SlogsPolicyDocuments.Read("workflow", language);
            Assert.Contains("plan.task.summary", procedure);
            Assert.Contains("revision: 2026.12.07.2", procedure);
            Assert.Contains("`accepted`", procedure);
            Assert.Contains("`passed`", procedure);
        }
    }

    [Fact]
    public void SetupDocumentIsAccessibleWithoutLoadingEveryProcedure()
    {
        Assert.Contains(SlogsMcpSetupGuide.KoreanPath, SlogsMcpPolicyPrompt.BuildKoreanMarkdown());
        Assert.Contains(SlogsMcpSetupGuide.EnglishPath, SlogsMcpPolicyPrompt.BuildEnglishMarkdown());
        Assert.Contains("링크만 주고 끝내지", SlogsMcpSetupGuide.Build());
        Assert.Contains("인증 오류", SlogsMcpSetupGuide.Build());
        Assert.Contains("채팅으로 보내도록 요청하지", SlogsMcpSetupGuide.Build());
        Assert.DoesNotContain(SlogsMcpSetupGuide.Build(), SlogsMcpPolicyPrompt.BuildKoreanMarkdown());
        Assert.DoesNotContain(SlogsTemplatePolicy.KoreanMarkdown, SlogsMcpPolicyPrompt.BuildKoreanMarkdown());
    }

    [Fact]
    public void ExplicitGoalCreationRequiresActualHostStateRatherThanAReportOnly()
    {
        Assert.Contains("실제 활성 상태를 조회", SlogsMcpPolicyPrompt.BuildKoreanMarkdown());
        Assert.Contains("진행 보고가 있다는 이유만으로 목표가 활성화됐다고 가정하지", SlogsMcpPolicyPrompt.BuildKoreanMarkdown());
        Assert.Contains("explicitly requests goal creation", SlogsMcpPolicyPrompt.BuildEnglishMarkdown());
        Assert.Contains("does not prove goal activation", SlogsMcpPolicyPrompt.BuildEnglishMarkdown());
    }

    [Theory]
    [InlineData("../core", "ko")]
    [InlineData("core", "ko")]
    [InlineData("memory", "../ko")]
    [InlineData("memory", "fr")]
    public void DocumentRegistryRejectsUnknownIdentifiersAndLanguages(string id, string language)
        => Assert.Throws<ArgumentException>(() => SlogsPolicyDocuments.Read(id, language));
}
