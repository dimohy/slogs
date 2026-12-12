namespace Slogs.Data;

public static class LlmWikiAttachmentLimits
{
    public const int MaxFileBytes = 10 * 1024 * 1024;
    public const int MaxFilesPerEntry = 20;
    public const long MaxOwnerBytes = 250L * 1024 * 1024;
    public const int MaxChunkBytes = 64 * 1024;
    public const string AcceptedExtensions = ".xlsx,.xls,.docx,.pptx,.pdf,.png,.jpg,.jpeg,.webp,.csv,.txt,.md";
}

public sealed record LlmWikiAttachmentUploadRequest(string FileName, string ContentBase64, string UsageInstructions, LlmWikiTemplateDefinition Template);
public sealed record LlmWikiAttachmentResponse(Guid Id, Guid EntryId, string FileName, string ContentType,
    int SizeBytes, string Sha256, string UsageInstructions, DateTime CreatedAt, LlmWikiTemplateDefinition Template);
public sealed record LlmWikiAttachmentChunkResponse(LlmWikiAttachmentResponse File, int Offset, int NextOffset,
    bool Complete, string ContentBase64);

// Semantic suitability is inspected by the submitting user/agent; server checks the required contract.
public sealed record LlmWikiTemplateDefinition(string Purpose, string Preserve, string Replace,
    string InspectionEvidence, bool ReusableTemplateConfirmed, bool SanitizedAndAuthorized);
