namespace Slogs.Data;

public static class SlogsSite
{
    public const string ForumHost = "slogs.dev";
    public const string SpaceHost = "space.slogs.dev";
    public const string ForumOrigin = "https://" + ForumHost;
    public const string SpaceOrigin = "https://" + SpaceHost;

    private static readonly HashSet<string> LegacySections = new(StringComparer.OrdinalIgnoreCase)
    {
        "space", "recent", "trending", "recommended", "feed", "post", "writer", "tag", "series", "write", "edit"
    };

    public static bool IsSpaceHost(string host) => string.Equals(host, SpaceHost, StringComparison.OrdinalIgnoreCase);

    public static bool IsForumHost(string host) => string.Equals(host, ForumHost, StringComparison.OrdinalIgnoreCase);

    public static string SitemapOrigin(string host) => IsSpaceHost(host) ? SpaceOrigin : ForumOrigin;

    public static bool IsForumPath(string path) =>
        path.Equals("/forum", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/forum/", StringComparison.OrdinalIgnoreCase);

    public static bool IsAdministrationPath(string path) =>
        path.Equals("/admin", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/admin/", StringComparison.OrdinalIgnoreCase)
        || path.TrimEnd('/').Equals("/forum/moderation", StringComparison.OrdinalIgnoreCase);

    public static bool IsForumView(Uri location) => !IsSpaceHost(location.Host)
        && (IsForumPath(location.AbsolutePath)
            || location.AbsolutePath == "/"
            || IsForumHost(location.Host) && !IsLegacySpacePath(location.AbsolutePath));

    public static bool IsLegacySpacePath(string path)
    {
        if (path.Length < 2 || path[0] != '/')
        {
            return false;
        }

        var separator = path.IndexOf('/', 1);
        var section = separator < 0 ? path[1..] : path[1..separator];
        return section.Length > 1 && section[0] == '@'
            || LegacySections.Contains(section)
            || path.TrimEnd('/').Equals("/me/likes", StringComparison.OrdinalIgnoreCase)
            || path.TrimEnd('/').Equals("/me/bookmarks", StringComparison.OrdinalIgnoreCase);
    }

    public static string ForumHome(Uri origin) => IsSpaceHost(origin.Host) ? ForumOrigin + "/" : "/";

    public static string SpaceHome(Uri origin) =>
        IsForumHost(origin.Host) ? SpaceOrigin + "/" : IsSpaceHost(origin.Host) ? "/" : "/space";

    public static string ForumLink(Uri origin, string path) =>
        IsSpaceHost(origin.Host) ? ForumOrigin + path : path;

    public static string SpaceLink(Uri origin, string path) =>
        IsForumHost(origin.Host) ? SpaceOrigin + path : path;

    public static string LogPath(string author, string slug) =>
        "/@" + Uri.EscapeDataString(author) + "/" + Uri.EscapeDataString(slug);
}
