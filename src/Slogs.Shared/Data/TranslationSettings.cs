namespace Slogs.Data;

public sealed record TranslationSettings(bool Enabled, string ChatModel, string PublicationModel, long Version);
public sealed record TranslationAdminState(bool Enabled, string ChatModel, string PublicationModel, long Version,
    string[] Models, long ChatQueued, long ContentQueued, long Failed);
