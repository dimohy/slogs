using System.Security.Cryptography;
using System.Text;

namespace Slogs.Data;

public sealed record SlogsMemoryCaptureCandidate(
    string Id, string Action, bool Eligible, bool ScopeAuthorized, bool Sensitive,
    bool CaptureChecked = false, bool RelatedFound = false, bool RelatedRead = false,
    Guid? EntryId = null, string? WriteTool = null, bool WriteSucceeded = false,
    bool ExistingContentMatches = false, bool ReadbackVerified = false,
    Guid? ReadbackEntryId = null, string? Reason = null, string? ExpectedContentSha256 = null,
    DateTime? WrittenAfterUtc = null)
{
    public string? DecisionText { get; init; }
}

public sealed record SlogsMemoryCaptureCompletionReport(IReadOnlyList<SlogsMemoryCaptureCandidate> Candidates)
{
    public Guid? TurnId { get; init; }
}

public static class SlogsMemoryCaptureCompletionContract
{
    public const string HashInstructions = "expectedContentSha256 is the SHA-256 hex of UTF-8(SourcePrompt + '\\n' + Content), using the complete current stored SourcePrompt including its activation header and the complete Content from llm_wiki_read. Insert exactly one LF between the fields; do not trim or normalize either field. Never hash Content alone or the formatted Markdown response. Verify that the read text matches the intended saved decision before submitting its hash. writtenAfterUtc is the UTC instant recorded before the write, not the readback time.";

    public static string FailureMessage(string error) => error switch
    {
        "MEMORY_EXPECTED_CONTENT_HASH_MISSING" => "저장한 내용을 비교할 해시값이 없습니다. 요청문과 본문 전체로 계산한 값을 제출하세요.",
        "MEMORY_STORED_CONTENT_MISMATCH" => "확인하려는 요청문·본문과 서버에 저장된 요청문·본문의 해시값이 다릅니다. 저장된 내용과 계산 범위를 확인하세요.",
        "MEMORY_SERVER_WRITE_PROVENANCE_MISSING" => "지정한 시각 이후의 저장 이력을 확인할 수 없습니다. 실제 저장 작업과 시작 시각을 확인하세요.",
        _ => error
    };

    public static string ContentHash(LlmWikiEntryResponse entry) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entry.SourcePrompt + "\n" + entry.Content)));

    public const string UserWithdrawn = "user-withdrawn";

    public static IReadOnlyList<string> ValidateState(SlogsMemoryCaptureCandidate candidate)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(candidate.Id)) errors.Add("MEMORY_CANDIDATE_ID_MISSING");
        if (candidate.Reason == UserWithdrawn)
        {
            if (candidate is not { Action: "skip", Eligible: false, ScopeAuthorized: false, Sensitive: false,
                    CaptureChecked: true, EntryId: null, WriteTool: null, WriteSucceeded: false,
                    ExistingContentMatches: false, ReadbackVerified: false, ReadbackEntryId: null,
                    ExpectedContentSha256: null, WrittenAfterUtc: null } || string.IsNullOrWhiteSpace(candidate.DecisionText))
                errors.Add("CORRECTION_WITHDRAWAL_INVALID");
            return errors;
        }
        if (candidate.Sensitive || !candidate.ScopeAuthorized)
        {
            if (candidate.Action != "skip" || candidate.Reason is not ("sensitive" or "outside-authorized-scope"))
                errors.Add("MEMORY_SCOPE_VIOLATION");
            return errors;
        }
        if (candidate.Action == "skip")
        {
            if (candidate.Reason is not ("non-durable" or "unverified" or "sensitive" or "outside-authorized-scope"))
                errors.Add("MEMORY_SKIP_REASON_INVALID");
            if (candidate.Eligible) errors.Add("MEMORY_REQUIRED_STORAGE_MISSING");
            return errors;
        }
        if (!candidate.CaptureChecked) errors.Add("MEMORY_INTAKE_MISSING");
        if (candidate.RelatedFound && !candidate.RelatedRead) errors.Add("MEMORY_RELATED_READ_MISSING");
        if (candidate.EntryId is null || candidate.EntryId == Guid.Empty) errors.Add("MEMORY_ENTRY_ID_INVALID");
        if (candidate.Action == "reuse")
        {
            if (!candidate.ExistingContentMatches) errors.Add("MEMORY_EXISTING_CONTENT_UNVERIFIED");
        }
        else if (candidate.Action is not ("remember" or "merge" or "update"))
            errors.Add("MEMORY_REQUIRED_STORAGE_MISSING");
        else if (candidate.WriteTool != "llm_wiki_" + candidate.Action || !candidate.WriteSucceeded)
            errors.Add("MEMORY_WRITE_RECEIPT_MISSING");
        if (!candidate.ReadbackVerified) errors.Add("MEMORY_READBACK_MISSING");
        if (candidate.ReadbackEntryId != candidate.EntryId) errors.Add("MEMORY_READBACK_ID_MISMATCH");
        return errors;
    }

    public static IReadOnlyList<string> ValidateStoredEntry(SlogsMemoryCaptureCandidate candidate, LlmWikiEntryResponse? entry)
    {
        if (candidate.Action == "skip") return [];
        var errors = new List<string>();
        // The MCP caller supplies an ID; the server resolves it through the authenticated owner's query.
        if (entry is null) return ["MEMORY_ENTRY_NOT_FOUND_FOR_OWNER"];
        if (entry.Id != candidate.EntryId) errors.Add("MEMORY_STORED_ID_MISMATCH");
        if (entry.IsPublic) errors.Add("MEMORY_PRIVATE_SCOPE_REQUIRED");
        if (string.IsNullOrWhiteSpace(candidate.ExpectedContentSha256))
            errors.Add("MEMORY_EXPECTED_CONTENT_HASH_MISSING");
        else if (!string.Equals(ContentHash(entry), candidate.ExpectedContentSha256, StringComparison.OrdinalIgnoreCase))
            errors.Add("MEMORY_STORED_CONTENT_MISMATCH");
        if (candidate.Action is "remember" or "merge" or "update")
        {
            if (candidate.WrittenAfterUtc is null || !entry.Sources.Any(source =>
                source.Action == candidate.Action && source.CreatedAt >= candidate.WrittenAfterUtc.Value.ToUniversalTime()))
                errors.Add("MEMORY_SERVER_WRITE_PROVENANCE_MISSING");
        }
        return errors;
    }
}
