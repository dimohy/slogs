using System.Reflection;

namespace Slogs.Data;

/// <summary>One registry for the compact session policy and explicitly triggered procedures.</summary>
public static class SlogsPolicyDocuments
{
    public static IReadOnlyList<string> DocumentIds { get; } = Array.AsReadOnly(
        new[] { "progress", "memory", "recall", "workflow", "sop", "templates" });

    public static string BuildCore(string language)
        => ReadResource("core", language)
            .Replace("{{VERSION}}", SlogsMcpPolicyPrompt.Version, StringComparison.Ordinal)
            .Replace("{{PROGRESS_CONTRACT}}", SlogsProgressReportContract.BuildPolicyContractMarkdown(), StringComparison.Ordinal);

    public static string Read(string documentId, string language = "ko")
    {
        ValidateLanguage(language);
        if (!DocumentIds.Contains(documentId, StringComparer.Ordinal))
            throw new ArgumentException("POLICY_DOCUMENT_UNKNOWN", nameof(documentId));
        var korean = language == "ko";
        var text = documentId switch
        {
            "progress" => ReadResource("progress", language) + "\n" + SlogsProgressReportContract.BuildPolicyContractMarkdown(),
            "memory" => ReadResource("memory", language) + "\n" +
                (korean ? SlogsMemorySelectionPolicy.KoreanMarkdown : SlogsMemorySelectionPolicy.EnglishMarkdown),
            "recall" => korean ? SlogsRecallApplicationContract.KoreanPolicyMarkdown : SlogsRecallApplicationContract.EnglishPolicyMarkdown,
            "workflow" => ReadResource("workflow", language),
            "sop" => korean ? SlogsSopReviewContract.KoreanPolicyMarkdown : SlogsSopReviewContract.EnglishPolicyMarkdown,
            "templates" => korean ? SlogsTemplatePolicy.KoreanMarkdown : SlogsTemplatePolicy.EnglishMarkdown,
            _ => throw new ArgumentException("POLICY_DOCUMENT_UNKNOWN", nameof(documentId))
        };
        var revision = documentId switch { "memory" => "2026.11.25.3", "workflow" => "2026.12.07.2", "recall" => "2026.11.11.1", _ => "2026.11.10.1" };
        return $"<!-- Slogs policy procedure: {documentId}; revision: {revision}; language: {language} -->\n\n{text.Trim()}\n";
    }

    private static string ReadResource(string name, string language)
    {
        ValidateLanguage(language);
        using var stream = typeof(SlogsPolicyDocuments).Assembly.GetManifestResourceStream($"Slogs.Policy.{name}.{language}.md")
            ?? throw new InvalidOperationException($"POLICY_RESOURCE_MISSING: {name}.{language}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static void ValidateLanguage(string language)
    {
        if (language is not ("ko" or "en")) throw new ArgumentException("POLICY_LANGUAGE_UNSUPPORTED", nameof(language));
    }
}
