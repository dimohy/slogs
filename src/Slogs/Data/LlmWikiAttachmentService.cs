using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Slogs.Data;

public sealed class LlmWikiAttachmentRecord
{
    public Guid Id { get; set; }
    public Guid EntryId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public int SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string UsageInstructions { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string Preserve { get; set; } = "";
    public string Replace { get; set; } = "";
    public string InspectionEvidence { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public byte[] Content { get; set; } = [];
}

public sealed partial class LlmWikiService
{
    public async Task<IReadOnlyList<LlmWikiAttachmentResponse>?> ListAttachmentsAsync(
        string ownerUserName, Guid entryId, CancellationToken cancellationToken = default)
    {
        var owner = NormalizeUser(ownerUserName);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (!await db.LlmWikiEntries.AnyAsync(x => x.Id == entryId && x.OwnerUserName == owner, cancellationToken)) return null;
        return await GetAttachmentMetadataAsync(db, owner, entryId, cancellationToken);
    }

    private static async Task<IReadOnlyList<LlmWikiAttachmentResponse>> GetAttachmentMetadataAsync(
        SlogsDbContext db, string owner, Guid entryId, CancellationToken cancellationToken)
        => await GetAttachmentMetadataAsync(db, owner, [entryId], cancellationToken);

    private static async Task<IReadOnlyList<LlmWikiAttachmentResponse>> GetAttachmentMetadataAsync(
        SlogsDbContext db, string owner, Guid[] entryIds, CancellationToken cancellationToken)
        => await db.LlmWikiAttachments.AsNoTracking().Where(x => entryIds.Contains(x.EntryId) && db.LlmWikiEntries.Any(e => e.Id == x.EntryId && e.OwnerUserName == owner))
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .Select(x => new LlmWikiAttachmentResponse(x.Id, x.EntryId, x.FileName, x.ContentType,
                x.SizeBytes, x.Sha256, x.UsageInstructions, x.CreatedAt,
                new LlmWikiTemplateDefinition(x.Purpose, x.Preserve, x.Replace, x.InspectionEvidence, true, true))).ToListAsync(cancellationToken);

    public async Task<LlmWikiAttachmentResponse?> AddAttachmentAsync(string ownerUserName, Guid entryId,
        LlmWikiAttachmentUploadRequest request, CancellationToken cancellationToken = default)
    {
        var owner = NormalizeUser(ownerUserName);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Serialize quota checks and writes for an owner across all Wiki entries.
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Users\" WHERE \"UserName\" = {owner} FOR UPDATE", cancellationToken);
        if (!await db.LlmWikiEntries.AnyAsync(x => x.Id == entryId && x.OwnerUserName == owner, cancellationToken)) return null;
        ValidateTemplateDefinition(request.Template);
        var name = request.FileName?.Trim() ?? "";
        if (name.Length is 0 or > 200 || name.IndexOfAny(['/', '\\', ':']) >= 0 || name.Any(char.IsControl)
            || name is "." or "..") throw new InvalidOperationException("WIKI_FILE_NAME_INVALID: 파일 이름을 확인하세요.");
        var usage = request.UsageInstructions?.Trim() ?? "";
        if (usage.Length is 0 or > 2000) throw new InvalidOperationException("WIKI_FILE_USAGE_REQUIRED: 사용 지침은 1~2000자여야 합니다.");
        var base64 = request.ContentBase64;
        if (string.IsNullOrEmpty(base64) || base64.Length > ((LlmWikiAttachmentLimits.MaxFileBytes + 2) / 3) * 4)
            throw new InvalidOperationException("WIKI_FILE_SIZE_INVALID: 파일당 최대 10MB입니다.");
        byte[] content;
        try { content = Convert.FromBase64String(base64); }
        catch (FormatException) { throw new InvalidOperationException("WIKI_FILE_BASE64_INVALID: 파일 인코딩이 올바르지 않습니다."); }
        if (content.Length is 0 or > LlmWikiAttachmentLimits.MaxFileBytes)
            throw new InvalidOperationException("WIKI_FILE_SIZE_INVALID: 빈 파일 또는 10MB 초과 파일입니다.");
        var contentType = ValidateAttachmentFormat(name, content);
        if (await db.LlmWikiAttachments.CountAsync(x => x.EntryId == entryId && db.LlmWikiEntries.Any(e => e.Id == x.EntryId && e.OwnerUserName == owner), cancellationToken)
            >= LlmWikiAttachmentLimits.MaxFilesPerEntry) throw new InvalidOperationException("WIKI_FILE_COUNT_LIMIT: 기억당 최대 20개입니다.");
        var used = await db.LlmWikiAttachments.Where(x => db.LlmWikiEntries.Any(e => e.Id == x.EntryId && e.OwnerUserName == owner)).SumAsync(x => (long)x.SizeBytes, cancellationToken);
        if (used + content.Length > LlmWikiAttachmentLimits.MaxOwnerBytes)
            throw new InvalidOperationException("WIKI_FILE_QUOTA_EXCEEDED: Wiki 파일 저장 한도 250MB를 초과합니다.");
        var file = new LlmWikiAttachmentRecord { Id = Guid.NewGuid(), EntryId = entryId,
            FileName = name, ContentType = contentType, SizeBytes = content.Length, Content = content,
            Sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(), UsageInstructions = usage, Purpose = request.Template.Purpose.Trim(), Preserve = request.Template.Preserve.Trim(),
            Replace = request.Template.Replace.Trim(), InspectionEvidence = request.Template.InspectionEvidence.Trim(), CreatedAt = DateTime.UtcNow };
        db.LlmWikiAttachments.Add(file);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(file.Id, entryId, name, contentType, file.SizeBytes, file.Sha256, usage, file.CreatedAt, ToTemplateDefinition(file));
    }

    public async Task<LlmWikiAttachmentChunkResponse?> ReadAttachmentAsync(string ownerUserName, Guid entryId,
        Guid attachmentId, int offset = 0, int count = LlmWikiAttachmentLimits.MaxChunkBytes, CancellationToken cancellationToken = default)
    {
        if (offset < 0 || count is < 1 or > LlmWikiAttachmentLimits.MaxChunkBytes)
            throw new InvalidOperationException("WIKI_FILE_RANGE_INVALID: offset >= 0, count 1~65536이어야 합니다.");
        var file = await GetAttachmentAsync(ownerUserName, entryId, attachmentId, cancellationToken);
        if (file is null) return null;
        if (offset > file.SizeBytes) throw new InvalidOperationException("WIKI_FILE_RANGE_INVALID: 파일 크기를 초과한 위치입니다.");
        var length = Math.Min(count, file.SizeBytes - offset);
        return new(new(file.Id, entryId, file.FileName, file.ContentType, file.SizeBytes, file.Sha256, file.UsageInstructions, file.CreatedAt, ToTemplateDefinition(file)),
            offset, offset + length, offset + length == file.SizeBytes, Convert.ToBase64String(file.Content, offset, length));
    }

    public async Task<LlmWikiAttachmentRecord?> GetAttachmentAsync(string ownerUserName, Guid entryId, Guid attachmentId,
        CancellationToken cancellationToken = default)
    {
        var owner = NormalizeUser(ownerUserName);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.LlmWikiAttachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId && x.EntryId == entryId
            && db.LlmWikiEntries.Any(e => e.Id == entryId && e.OwnerUserName == owner), cancellationToken);
    }

    public async Task<bool> DeleteAttachmentAsync(string ownerUserName, Guid entryId, Guid attachmentId,
        CancellationToken cancellationToken = default)
    {
        var owner = NormalizeUser(ownerUserName);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.LlmWikiAttachments.Where(x => x.Id == attachmentId && x.EntryId == entryId
            && db.LlmWikiEntries.Any(e => e.Id == entryId && e.OwnerUserName == owner)).ExecuteDeleteAsync(cancellationToken) == 1;
    }

    private static LlmWikiTemplateDefinition ToTemplateDefinition(LlmWikiAttachmentRecord file)
        => new(file.Purpose, file.Preserve, file.Replace, file.InspectionEvidence, true, true);

    internal static void ValidateTemplateDefinition(LlmWikiTemplateDefinition? template)
    {
        if (template is null || !template.ReusableTemplateConfirmed || !template.SanitizedAndAuthorized
            || new[] { template.Purpose, template.Preserve, template.Replace, template.InspectionEvidence }
                .Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 2000))
            throw new InvalidOperationException("WIKI_TEMPLATE_REVIEW_REQUIRED: 반복 사용 목적, 유지할 요소, 바꿀 요소, 원본 검토 근거와 개인정보 제거·사용 권한 확인이 필요합니다. 일반 자료 보관은 지원하지 않습니다.");
    }

    internal static string ValidateAttachmentFormat(string name, byte[] bytes)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var span = bytes.AsSpan();
        bool Starts(byte[] signature) => bytes.AsSpan().StartsWith(signature);
        string? type = extension switch
        {
            ".png" when Starts([137,80,78,71,13,10,26,10]) => "image/png",
            ".jpg" or ".jpeg" when Starts([255,216,255]) => "image/jpeg",
            ".webp" when span.Length >= 12 && span[..4].SequenceEqual("RIFF"u8) && span.Slice(8,4).SequenceEqual("WEBP"u8) => "image/webp",
            ".pdf" when Starts("%PDF-"u8.ToArray()) => "application/pdf",
            ".xls" when Starts([208,207,17,224,161,177,26,225]) => "application/vnd.ms-excel",
            ".csv" or ".txt" or ".md" => ValidateText(bytes, extension),
            ".xlsx" or ".docx" or ".pptx" => ValidateOffice(bytes, extension),
            _ => null
        };
        return type ?? throw new InvalidOperationException("WIKI_FILE_FORMAT_INVALID: 지원 형식과 실제 파일 내용이 일치해야 합니다.");
    }

    private static string? ValidateText(byte[] bytes, string extension)
    {
        try
        {
            var text = new UTF8Encoding(false, true).GetString(bytes);
            if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return null;
            return extension == ".csv" ? "text/csv" : extension == ".md" ? "text/markdown" : "text/plain";
        }
        catch (DecoderFallbackException) { return null; }
    }

    private static string? ValidateOffice(byte[] bytes, string extension)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var main = extension switch { ".xlsx" => "xl/workbook.xml", ".docx" => "word/document.xml", _ => "ppt/presentation.xml" };
            if (zip.Entries.Count > 10000 || zip.GetEntry("[Content_Types].xml") is null || zip.GetEntry(main) is null
                || zip.Entries.Any(x => x.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase))) return null;
            return extension switch { ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                _ => "application/vnd.openxmlformats-officedocument.presentationml.presentation" };
        }
        catch (InvalidDataException) { return null; }
    }
}
