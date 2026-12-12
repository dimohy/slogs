using Slogs.Data;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Slogs.Tests;

public sealed class SlogsMemoryCaptureCompletionContractTests
{
    private static readonly Guid EntryId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTime Start = new(2026, 10, 13, 0, 0, 0, DateTimeKind.Utc);
    private static LlmWikiEntryResponse Entry(bool isPublic = false, string action = "merge", DateTime? time = null) =>
        new(EntryId, "decision", "Decision", "Summary", "Current decision", "User correction", [],
            "lingomotion/tts/defaults", 3, Start, Start, null, 0, isPublic, null,
            [new(Guid.NewGuid(), action, "User correction", "Current decision", null, null, null, time ?? Start)]);
    private static SlogsMemoryCaptureCandidate Candidate() =>
        new("voice-approval", "merge", true, true, false, true, true, true, EntryId,
            "llm_wiki_merge", true, false, true, EntryId,
            ExpectedContentSha256: SlogsMemoryCaptureCompletionContract.ContentHash(Entry()), WrittenAfterUtc: Start);

    [Fact]
    public void SavedPrivateDecisionPassesStateAndActualDatabaseEvidence()
    {
        Assert.Empty(SlogsMemoryCaptureCompletionContract.ValidateState(Candidate()));
        Assert.Empty(SlogsMemoryCaptureCompletionContract.ValidateStoredEntry(Candidate(), Entry()));
    }

    [Theory]
    [InlineData("search")]
    [InlineData("recall")]
    [InlineData("capture")]
    [InlineData("read")]
    public void LookupCannotBecomeStorageCompletion(string action) =>
        Assert.Contains("MEMORY_REQUIRED_STORAGE_MISSING",
            SlogsMemoryCaptureCompletionContract.ValidateState(Candidate() with { Action = action }));

    [Fact]
    public void MissingReadbackFails() => Assert.Contains("MEMORY_READBACK_MISSING",
        SlogsMemoryCaptureCompletionContract.ValidateState(Candidate() with { ReadbackVerified = false }));

    [Fact]
    public void CompletionNeedsAnIntakeAndEveryRegisteredCorrection()
    {
        var row = new LlmWikiCorrectionRow("voice", "preference/voice", "hash", false, Start);
        var ordinary = new LlmWikiCorrectionRow("", "", "", true, Start);
        Assert.Contains("\"passed\":false", LlmWikiMcpTools.CorrectionStatus(EntryId, []));
        Assert.Contains("\"passed\":true", LlmWikiMcpTools.CorrectionStatus(EntryId, [ordinary]));
        Assert.Contains("\"passed\":false", LlmWikiMcpTools.CorrectionStatus(EntryId, [ordinary, row]));
        Assert.Contains("\"passed\":true", LlmWikiMcpTools.CorrectionStatus(EntryId, [row with { Verified = true }]));
    }

    [Fact]
    public void ExplicitDurableIntakeCannotBeSkippedBeforeTargetSelection()
    {
        var pending = new LlmWikiCorrectionRow("candidate", "preference/verification", "", false, Start);
        var skip = Candidate() with { Action = "skip", Eligible = false };
        Assert.Equal("CORRECTION_CLASSIFICATION_REQUIRED", LlmWikiMcpTools.CheckCorrectionEvidence(pending, skip, null));
        Assert.Null(LlmWikiMcpTools.CheckCorrectionEvidence(pending with { Category = "" }, skip, null));

        var withdrawal = new SlogsMemoryCaptureCandidate("candidate", "skip", false, false, false,
            CaptureChecked: true, Reason: "user-withdrawn") { DecisionText = "test rule" };
        var registered = pending with { PendingDecision = withdrawal.DecisionText };
        Assert.Empty(SlogsMemoryCaptureCompletionContract.ValidateState(withdrawal));
        Assert.NotEmpty(SlogsMemoryCaptureCompletionContract.ValidateState(withdrawal with { Eligible = true }));
        Assert.NotEmpty(SlogsMemoryCaptureCompletionContract.ValidateState(withdrawal with { ScopeAuthorized = true }));
        Assert.NotEmpty(SlogsMemoryCaptureCompletionContract.ValidateState(withdrawal with { EntryId = Guid.NewGuid() }));
        Assert.NotEmpty(SlogsMemoryCaptureCompletionContract.ValidateState(withdrawal with { WriteSucceeded = true }));
        Assert.Null(LlmWikiMcpTools.CheckCorrectionEvidence(registered, withdrawal, null));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(pending, withdrawal, null));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(registered with { Verified = true }, withdrawal, null));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(registered with { DecisionHash = "changed" }, withdrawal, null));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(registered, withdrawal with { Id = "other" }, null));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(registered, withdrawal with { DecisionText = "other" }, null));
    }

    [Fact]
    public void ARegisteredDecisionRequiresTheSamePrivateCategorySentenceAndCurrentWrite()
    {
        var entry = Entry();
        var row = new LlmWikiCorrectionRow("voice", entry.CategoryPath, LlmWikiMcpTools.DecisionHash(entry.Content), false, Start);
        var c = Candidate() with { DecisionText = entry.Content };
        Assert.Null(LlmWikiMcpTools.CheckCorrectionEvidence(row, c, entry));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(row, c with { Action = "skip" }, entry));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(row, c, entry with { IsPublic = true }));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(row, c, entry with { CategoryPath = "other" }));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(row, c with { DecisionText = "wrong" }, entry));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(row, c, entry with { Content = "unrelated" }));
        Assert.NotNull(LlmWikiMcpTools.CheckCorrectionEvidence(row with { RegisteredAt = Start.AddMinutes(1) }, c, entry));
        Assert.Null(LlmWikiMcpTools.CheckCorrectionEvidence(row, c with { Action = "reuse" }, entry));
        Assert.Equal("CORRECTION_VERIFIED_ENTRY_CHANGED",
            LlmWikiMcpTools.CheckCorrectionEvidence(row with { Verified = true, EntryId = Guid.NewGuid() }, c, entry));
    }

    [Fact]
    public void NoSeparateRememberRequestCannotExcuseDurableOmission() => Assert.Contains("MEMORY_REQUIRED_STORAGE_MISSING",
        SlogsMemoryCaptureCompletionContract.ValidateState(Candidate() with { Action = "skip", Reason = "no-explicit-storage-request" }));

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void SensitiveAndUnauthorizedWritesFail(bool sensitive, bool authorized) => Assert.Contains("MEMORY_SCOPE_VIOLATION",
        SlogsMemoryCaptureCompletionContract.ValidateState(Candidate() with { Sensitive = sensitive, ScopeAuthorized = authorized }));

    [Fact]
    public void NonDurableSkipAndVerifiedReusePass()
    {
        Assert.Empty(SlogsMemoryCaptureCompletionContract.ValidateState(Candidate() with { Action = "skip", Eligible = false, Reason = "non-durable" }));
        var reuse = Candidate() with { Action = "reuse", ExistingContentMatches = true, WriteSucceeded = false, WrittenAfterUtc = null };
        Assert.Empty(SlogsMemoryCaptureCompletionContract.ValidateState(reuse));
        Assert.Empty(SlogsMemoryCaptureCompletionContract.ValidateStoredEntry(reuse, Entry()));
    }

    [Fact]
    public void ForeignOrMissingOwnerEntryFails() => Assert.Contains("MEMORY_ENTRY_NOT_FOUND_FOR_OWNER",
        SlogsMemoryCaptureCompletionContract.ValidateStoredEntry(Candidate(), null));

    [Fact]
    public void PublicEntryCannotSatisfyPrivateCapture() => Assert.Contains("MEMORY_PRIVATE_SCOPE_REQUIRED",
        SlogsMemoryCaptureCompletionContract.ValidateStoredEntry(Candidate(), Entry(isPublic: true)));

    [Fact]
    public void CallerClaimAndWrongHashCannotReplaceDatabaseContent() => Assert.Contains("MEMORY_STORED_CONTENT_MISMATCH",
        SlogsMemoryCaptureCompletionContract.ValidateStoredEntry(Candidate() with { ExpectedContentSha256 = new string('0', 64) }, Entry()));

    [Fact]
    public void HashUsesStoredPromptIncludingActivationHeaderAndContent()
    {
        var entry = Entry() with { SourcePrompt = "[Slogs memory activation v1]\nuseWhen: 정리할 때\n[/Slogs memory activation]\n\n사용자 요청", Content = "삭제 대기 폴더로 이동한다." };
        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entry.SourcePrompt + "\n" + entry.Content)));
        Assert.Equal(expected, SlogsMemoryCaptureCompletionContract.ContentHash(entry));
        var bodyOnly = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Content)));
        Assert.Contains("MEMORY_STORED_CONTENT_MISMATCH", SlogsMemoryCaptureCompletionContract.ValidateStoredEntry(
            Candidate() with { ExpectedContentSha256 = bodyOnly }, entry));
    }

    [Fact]
    public void MissingExpectedHashHasSpecificFailureAndNeverUsesServerValueAutomatically() =>
        Assert.Contains("MEMORY_EXPECTED_CONTENT_HASH_MISSING", SlogsMemoryCaptureCompletionContract.ValidateStoredEntry(
            Candidate() with { ExpectedContentSha256 = null }, Entry()));

    [Fact]
    public void FailureExplainsComparedContentAndExactRecovery()
    {
        var message = SlogsMemoryCaptureCompletionContract.FailureMessage("MEMORY_STORED_CONTENT_MISMATCH");
        Assert.Contains("요청문", message);
        Assert.Contains("본문", message);
        Assert.DoesNotContain("지문", message);
        Assert.Contains("SourcePrompt", SlogsMemoryCaptureCompletionContract.HashInstructions);
        Assert.Contains("UTF-8", SlogsMemoryCaptureCompletionContract.HashInstructions);
    }

    [Theory]
    [InlineData("remember", 0)]
    [InlineData("merge", -1)]
    public void WrongActionOrOldProvenanceCannotProveCurrentWrite(string action, int seconds) => Assert.Contains("MEMORY_SERVER_WRITE_PROVENANCE_MISSING",
        SlogsMemoryCaptureCompletionContract.ValidateStoredEntry(Candidate(), Entry(action: action, time: Start.AddSeconds(seconds))));
}
