using System.Globalization;

namespace Slogs.Data;

public sealed class UiText
{
    private static readonly Dictionary<string, string[]> Strings = ReadCatalog();
    private static readonly UiText English = new(PostLanguages.English);
    private readonly int column;

    public UiText(string language)
    {
        Language = PostLanguages.BrowserChoice(language) ?? PostLanguages.English;
        (column, EditorLocale) = Language switch
        {
            PostLanguages.Korean => (0, "ko_KR"),
            PostLanguages.SimplifiedChinese => (2, "zh_CN"),
            PostLanguages.Japanese => (3, "ja_JP"),
            _ => (1, "en_US")
        };
    }

    public static UiText Default => English;
    public string Language { get; }
    public string EditorLocale { get; }
    public string MarkdownPlaceholder => this["마크다운으로 본문을 작성하세요."];
    public string this[string key] => Strings[key][column];

    public string PostTitle(BlogPost post) => post.IsDraft && string.IsNullOrWhiteSpace(post.Title)
        ? this["제목 없음"] : post.Title;

    public string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.InvariantCulture, this[key], arguments);

    private static Dictionary<string, string[]> ReadCatalog()
    {
        using var resource = typeof(UiText).Assembly.GetManifestResourceStream("Slogs.UiText")
            ?? throw new InvalidOperationException("Missing Slogs UI translations.");
        using var reader = new StreamReader(resource);
        var catalog = new Dictionary<string, string[]>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("# ", StringComparison.Ordinal))
            {
                continue;
            }

            var values = line.Split('\t');
            if (values.Length != 4 || values.Any(string.IsNullOrWhiteSpace) || !catalog.TryAdd(values[0], values))
            {
                throw new InvalidOperationException($"Invalid Slogs UI translations: {values[0]}");
            }
        }

        return catalog;
    }
}
