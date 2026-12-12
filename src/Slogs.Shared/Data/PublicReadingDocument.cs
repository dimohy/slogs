namespace Slogs.Data;

public sealed record PublicReadingDocument(
    string Path, string Title, string Author, string Summary, string Body,
    DateTime PublishedAt, DateTime UpdatedAt, string Language)
{
    public string? AuthorPath { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Series { get; init; } = [];
    public string? ImageUrl { get; init; }
    public int? ReadTimeMinutes { get; init; }
    public bool UseLanguageAddress { get; init; }
    public string HtmlPath => UseLanguageAddress ? PostLanguages.Link(Path, Language) : Path;
    public string MarkdownPath => UseLanguageAddress ? PostLanguages.Link(Path + ".md", Language) : Path + ".md";
}

public sealed record PublicReadingGroup(PublicReadingDocument Original, IReadOnlyList<PublicReadingDocument> Translations)
{
    public IEnumerable<PublicReadingDocument> Editions =>
        Translations.OrderBy(document => document.Language, StringComparer.Ordinal).Prepend(Original)
            .Select(document => document with { UseLanguageAddress = Translations.Count > 0 });

    public PublicReadingDocument? Select(string? language)
    {
        if (language is null)
        {
            return Original;
        }

        var selected = PostLanguages.ManualChoice(language);
        return selected is null ? null : Editions.FirstOrDefault(document => document.Language == selected);
    }
}
