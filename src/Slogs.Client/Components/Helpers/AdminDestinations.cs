namespace Slogs.Components.Helpers;

internal static class AdminDestinations
{
    public const string Home = "/admin";
    public const string Users = "users";
    public const string LlmWiki = "llm-wiki";
    public const string Obsidian = "obsidian";
    public const string Translations = "translations";
    public const string Organizations = "organizations";
    public const string Reports = "reports";
    public const string Announcement = "announcement";

    public static readonly AdminSection[] Sections =
    [
        new("계정과 기록",
        [
            new(Users, "슬로거", "회원과 작성 기록을 확인하고 공개 이름을 관리합니다.", UsersHref(Users)),
            new(LlmWiki, "LLM Wiki", "기억 사용 현황과 Agent 회상 품질을 확인합니다.", UsersHref(LlmWiki)),
            new(Obsidian, "노트 Vault", "로컬 노트 Vault, 노트 원문, 연결 기록을 함께 관리합니다.", UsersHref(Obsidian)),
            new(Organizations, "조직 LLM Wiki", "조직을 만들고 소유자를 지정합니다.", "/admin/organizations")
        ]),
        new("서비스 운영",
        [
            new(Translations, "자동 번역", "번역 모델을 설정하고 대기 중인 작업을 확인합니다.", UsersHref(Translations)),
            // Admin sessions belong to each site, so open forum operations on the current host too.
            new(Reports, "포럼 신고 관리", "신고받은 글을 검토하고 처리합니다.", "/admin/reports"),
            new(Announcement, "공지 작성", "운영 공지를 작성하고 포럼에 올립니다.", "/admin/announcement")
        ])
    ];

    public static AdminDestination For(string id) => Sections.SelectMany(section => section.Destinations).Single(item => item.Id == id);

    public static string Active(Uri location) => location.AbsolutePath.TrimEnd('/').ToLowerInvariant() switch
    {
        "/admin/users" => NormalizeUsersView(System.Web.HttpUtility.ParseQueryString(location.Query)["view"]),
        "/admin/organizations" => Organizations,
        "/admin/reports" or "/forum/moderation" => Reports,
        "/admin/announcement" => Announcement,
        _ => Home
    };

    public static string NormalizeUsersView(string? view) => view?.Trim().ToLowerInvariant() switch
    {
        LlmWiki => LlmWiki,
        Obsidian => Obsidian,
        Translations => Translations,
        _ => Users
    };

    private static string UsersHref(string view) => $"/admin/users?view={view}";

    internal sealed record AdminSection(string Title, AdminDestination[] Destinations);

    internal sealed record AdminDestination(string Id, string Title, string Description, string Path);
}
