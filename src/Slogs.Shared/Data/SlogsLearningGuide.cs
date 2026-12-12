namespace Slogs.Data;

public sealed record SlogsLearningGuide(string Path, string Title, string Description)
{
    public const string CodexMemoryPath = "/start/codex-memory";
    public const string ObsidianNotePath = "/start/obsidian-note";
    public const string AgentsMdPath = "/start/agents-md";

    public static IReadOnlyList<SlogsLearningGuide> All { get; } = Array.AsReadOnly(new[]
    {
        new SlogsLearningGuide(CodexMemoryPath, "새 Codex 대화에서 작업 기준 다시 쓰기",
            "Codex에 Slogs LLM Wiki를 연결하고, 비공개로 남긴 기준을 새 대화에서 찾아 실제 작업에 적용해 봅니다."),
        new SlogsLearningGuide(ObsidianNotePath, "옵시디언 노트 한 장으로 슬로그 초안 만들기",
            "Slogs Sync로 옵시디언의 Markdown 노트 한 장을 보내고, 슬로그에서 작성자만 볼 수 있는 초안을 확인합니다."),
        new SlogsLearningGuide(AgentsMdPath, "AGENTS.md와 LLM Wiki에 무엇을 남길까?",
            "저장소의 빌드·테스트 규칙은 AGENTS.md에, 여러 작업에서 다시 참고할 판단 기준은 Slogs LLM Wiki에 남기는 방법입니다.")
    });

    public static SlogsLearningGuide? Find(string? path) =>
        path is null ? null : All.FirstOrDefault(guide => path.TrimEnd('/').Equals(guide.Path, StringComparison.OrdinalIgnoreCase));
}
