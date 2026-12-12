namespace Slogs.Data;

public sealed record HomeShareCard(
    string Title, string Description, string Locale, string ImagePath, string ImageAlt)
{
    public const int ImageWidth = 1200;
    public const int ImageHeight = 630;
    public const string ImageType = "image/png";

    public static HomeShareCard ForForum(string language)
    {
        var (title, description, imageAlt) = language switch
        {
            PostLanguages.English => ("Slogs Forum", "Share what you build and talk about vibe coding and AI with other builders.", "Slogs Forum logo with overlapping speech bubbles"),
            PostLanguages.SimplifiedChinese => ("Slogs 论坛", "分享你做的应用，交流氛围编程和 AI 实践。", "Slogs 论坛标志与交叠的对话气泡"),
            PostLanguages.Japanese => ("Slogs フォーラム", "作ったアプリを紹介し、バイブコーディングや AI 活用について語り合える場所。", "Slogs フォーラムのロゴと重なる吹き出し"),
            _ => ("Slogs 포럼", "만든 앱을 공유하고 바이브 코딩과 AI 활용 경험을 나눠요.", "Slogs 포럼 로고와 겹쳐진 말풍선")
        };

        return new(title, description, GetLocale(language), "/images/share/forum-v1.png", imageAlt);
    }

    public static HomeShareCard ForSpace(string language)
    {
        var (title, description, imageAlt) = language switch
        {
            PostLanguages.English => ("Slogs Space", "Write about what you learn and follow logs and series by other writers.", "Slogs Space logo with layered pages"),
            PostLanguages.SimplifiedChinese => ("Slogs 空间", "记录所学所想，阅读其他作者的日志与系列文章。", "Slogs 空间标志与层叠的书页"),
            PostLanguages.Japanese => ("Slogs スペース", "学んだことを書き残し、ほかの書き手のログや連載を読める場所。", "Slogs スペースのロゴと重なるページ"),
            _ => ("슬로그", "배운 것을 글로 남기고 다른 사람의 기록과 연재를 읽어요.", "슬로그 로고와 겹쳐진 글 페이지")
        };

        return new(title, description, GetLocale(language), "/images/share/space-v1.png", imageAlt);
    }

    public static string GetLocale(string language) => language switch
    {
        PostLanguages.English => "en_US",
        PostLanguages.SimplifiedChinese => "zh_CN",
        PostLanguages.Japanese => "ja_JP",
        PostLanguages.Korean => "ko_KR",
        _ => "en_US"
    };
}
