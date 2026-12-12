namespace Slogs.Data;

/// <summary>Owner-authored selection metadata; procedures and evidence stay in Content.
/// Stored in SourcePrompt so existing provenance, hashing and owner boundaries also cover it.</summary>
public sealed record LlmWikiActivationProfile(string UseWhen, string AvoidWhen, string Scope)
{
    public const string Start = "[Slogs memory activation v1]";
    public const string End = "[/Slogs memory activation]";

    public void Validate()
    {
        ValidateField(UseWhen, 240);
        ValidateField(AvoidWhen, 240);
        ValidateField(Scope, 120);
    }

    private static void ValidateField(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximum
            || value.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029')
            || value.Contains(Start, StringComparison.Ordinal) || value.Contains(End, StringComparison.Ordinal))
            throw new ArgumentException("LLM_WIKI_ACTIVATION_INVALID: useWhen/avoidWhen/scope must be nonempty single lines within 240/240/120 characters.");
    }

    public static LlmWikiActivationProfile? Read(string prompt)
    {
        if (!prompt.StartsWith(Start, StringComparison.Ordinal)) return null;
        var lines = prompt.ReplaceLineEndings("\n").Split('\n', 6);
        if (lines.Length < 5 || lines[0] != Start || lines[4] != End
            || !lines[1].StartsWith("useWhen: ", StringComparison.Ordinal)
            || !lines[2].StartsWith("avoidWhen: ", StringComparison.Ordinal)
            || !lines[3].StartsWith("scope: ", StringComparison.Ordinal))
            throw new ArgumentException("LLM_WIKI_ACTIVATION_INVALID: malformed activation header.");
        var profile = new LlmWikiActivationProfile(lines[1][9..], lines[2][11..], lines[3][7..]);
        profile.Validate();
        return profile;
    }

    public static string Apply(string prompt, LlmWikiActivationProfile? profile, string? previousPrompt = null)
    {
        var supplied = Read(prompt);
        profile ??= supplied ?? (previousPrompt is null ? null : Read(previousPrompt));
        if (profile is null) return prompt;
        profile.Validate();
        var body = supplied is null ? prompt : prompt[(prompt.IndexOf(End, StringComparison.Ordinal) + End.Length)..].TrimStart();
        return $"{Start}\nuseWhen: {profile.UseWhen}\navoidWhen: {profile.AvoidWhen}\nscope: {profile.Scope}\n{End}\n\n{body}";
    }

    public static string DecisionText(string prompt) => Read(prompt) is null ? prompt
        : prompt[(prompt.IndexOf(End, StringComparison.Ordinal) + End.Length)..].TrimStart();

    public string SelectionMarkdown() => $"  - useWhen: {UseWhen}\n  - avoidWhen: {AvoidWhen}\n  - scope: {Scope}\n";
}
