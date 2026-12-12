using Microsoft.Net.Http.Headers;

namespace Slogs.Data;

public sealed class ContentLanguage(IHttpContextAccessor context)
{
    public static string? Translation(string? editions, string language)
    {
        if (editions is null) return null;
        using var document = System.Text.Json.JsonDocument.Parse(editions);
        return document.RootElement.TryGetProperty(language, out var translated) ? translated.GetString() : null;
    }
    public const string Default = PostLanguages.English;
    public const string CookieName = "slogs-ui-language";

    public string Current
    {
        get
        {
            var request = context.HttpContext?.Request;
            if (request is not null && SlogsLearningGuide.Find(request.Path.Value) is not null
                && PostLanguages.ManualChoice(request.Query["lang"].ToString()) is { } edition)
            {
                return edition;
            }

            return PostLanguages.ManualChoice(request?.Cookies[CookieName])
                ?? Select(request?.GetTypedHeaders().AcceptLanguage ?? []);
        }
    }

    public string For(string? manualLanguage) => string.IsNullOrWhiteSpace(manualLanguage)
        ? Current
        : PostLanguages.BrowserChoice(manualLanguage) ?? Default;

    public static string Select(IList<StringWithQualityHeaderValue> preferences)
    {
        foreach (var preference in preferences.OrderByDescending(value => value.Quality ?? 1))
        {
            if (preference.Quality == 0) break;

            if (PostLanguages.BrowserChoice(preference.Value.ToString()) is { } language) return language;
        }

        return Default;
    }
}
