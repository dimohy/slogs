namespace Slogs.Data;

public static class PostLanguages
{
    public const string Korean = "ko";
    public const string English = "en";
    public const string Japanese = "ja";
    public const string SimplifiedChinese = "zh-Hans";

    public static IReadOnlyList<string> Supported { get; } = Array.AsReadOnly(
        new[] { Korean, English, Japanese, SimplifiedChinese });

    public static string? ManualChoice(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        Korean => Korean,
        English => English,
        Japanese => Japanese,
        "zh" or "zh-hans" => SimplifiedChinese,
        _ => null
    };

    public static string? BrowserChoice(string? value)
    {
        if (ManualChoice(value) is { } exact)
        {
            return exact;
        }

        var parts = value?.Trim().ToLowerInvariant().Split('-');
        if (parts is not { Length: > 1 })
        {
            return null;
        }

        if (parts[0] != "zh")
        {
            return ManualChoice(parts[0]);
        }

        return parts[1] is "hans" or "cn" or "sg" ? SimplifiedChinese : null;
    }

    public static string[] Registered(string original, IEnumerable<string?> translations)
    {
        var available = translations.Append(original).ToHashSet(StringComparer.Ordinal);
        return Supported.Where(available.Contains).ToArray();
    }

    public static string Label(string language) => language switch
    {
        Korean => "한국어",
        English => "English",
        Japanese => "日本語",
        SimplifiedChinese => "简体中文",
        _ => language
    };

    public static string Link(string path, string? manualLanguage) => ManualChoice(manualLanguage) is { } language
        ? path + "?lang=" + Uri.EscapeDataString(language)
        : path;
}
