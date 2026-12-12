namespace Slogs.Data;

public static class SlogsMcpPolicyPrompt
{
    public const string Version = "2026.11.25.2";
    public const string SeedKoreanPromptSha256 = "28B6D45F19003AE08A18E838CFE19C1FD9A49BC14160C447CB75CCD5A8FE11CA";
    public const string SeedEnglishPromptSha256 = "5DF544E1A0590DC695C073F54D43C38C841217EAF0044BDB4924B8412E5DC64F";
    public const string McpPath = "/mcp";
    public const string PublicPath = "/prompts/slogs-mcp.md";
    public const string KoreanPublicPath = "/prompts/slogs-mcp.ko.md";
    public const string EnglishPublicPath = "/prompts/slogs-mcp.en.md";
    public const string VersionPath = "/prompts/slogs-mcp.version";
    public const string DefaultPublicBaseUrl = "https://slogs.dev";
    public const string DefaultMcpUrl = $"{DefaultPublicBaseUrl}{McpPath}";
    public const string DefaultPublicUrl = $"{DefaultPublicBaseUrl}{PublicPath}";
    public const string DefaultKoreanPublicUrl = $"{DefaultPublicBaseUrl}{KoreanPublicPath}";
    public const string DefaultEnglishPublicUrl = $"{DefaultPublicBaseUrl}{EnglishPublicPath}";
    public const string DefaultVersionUrl = $"{DefaultPublicBaseUrl}{VersionPath}";

    public static string KoreanAgentsPolicyBlock => SlogsPolicyDocuments.Read("workflow", "ko");
    public static string EnglishAgentsPolicyBlock => SlogsPolicyDocuments.Read("workflow", "en");

    public static string BuildMarkdown() => BuildKoreanMarkdown();
    public static string BuildKoreanMarkdown() => SlogsPolicyDocuments.BuildCore("ko");
    public static string BuildEnglishMarkdown() => SlogsPolicyDocuments.BuildCore("en");

    public static string BuildPromptUrl(string? publicBaseUrl = null)
    {
        var baseUrl = string.IsNullOrWhiteSpace(publicBaseUrl)
            ? DefaultPublicBaseUrl
            : publicBaseUrl.Trim();

        return $"{baseUrl.TrimEnd('/')}{PublicPath}";
    }

    public static string BuildKoreanPromptUrl(string? publicBaseUrl = null)
    {
        var baseUrl = string.IsNullOrWhiteSpace(publicBaseUrl)
            ? DefaultPublicBaseUrl
            : publicBaseUrl.Trim();

        return $"{baseUrl.TrimEnd('/')}{KoreanPublicPath}";
    }

    public static string BuildEnglishPromptUrl(string? publicBaseUrl = null)
    {
        var baseUrl = string.IsNullOrWhiteSpace(publicBaseUrl)
            ? DefaultPublicBaseUrl
            : publicBaseUrl.Trim();

        return $"{baseUrl.TrimEnd('/')}{EnglishPublicPath}";
    }

    public static string BuildVersionUrl(string? publicBaseUrl = null)
    {
        var baseUrl = string.IsNullOrWhiteSpace(publicBaseUrl)
            ? DefaultPublicBaseUrl
            : publicBaseUrl.Trim();

        return $"{baseUrl.TrimEnd('/')}{VersionPath}";
    }

    public static string BuildVersionText() => $"{Version}\n";
}
