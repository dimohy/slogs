namespace Slogs.Data;

/// <summary>On-demand bootstrap instructions, accessible before MCP is connected.</summary>
public static class SlogsMcpSetupGuide
{
    public const string KoreanPath = "/prompts/slogs-mcp-install.ko.md";
    public const string EnglishPath = "/prompts/slogs-mcp-install.en.md";

    public static string Build(bool english = false) => english ? EnglishMarkdown : KoreanMarkdown;

    public const string KoreanMarkdown = """
        # Slogs LLM Wiki 설치 및 연결 안내

        이 문서는 새 연결 또는 연결 복구에만 읽습니다. 정책을 붙여넣은 것과 MCP 연결은 별개입니다.

        ## 먼저 상태 확인
        1. 노출된 도구에서 `llm_wiki_instructions`를 찾습니다. 없으면 호스트의 MCP·플러그인·커넥터 discovery에서 Slogs를 한 번 찾습니다.
        2. 호출 성공이면 연결된 상태입니다. 설치 가이드를 표시하거나 키·적용 범위를 다시 묻지 않고 작업을 계속합니다.
        3. discovery 후에도 도구가 없고 연결 설정도 없으면 아래 설치 절차를 즉시 설명합니다. 링크만 주고 끝내지 않습니다.
        4. 설정은 있으나 도구가 안 보이면 호스트에서 연결을 활성화하고 도구 목록을 갱신합니다. 인증 오류는 키·권한 만료를, 네트워크 오류는 서버 연결을 확인합니다. 이를 미설치로 단정해 재설치하지 않습니다.
        5. discovery를 지원하지 않거나 상태를 확인할 수 없으면 확인하지 못한 부분을 밝히고, 사용 중인 호스트와 연결 설정 유무만 묻습니다. 비밀값은 묻지 않습니다.

        ## 새 연결
        Codex, GitHub Copilot CLI, Claude Code 사용자는 [플러그인 다운로드와 제품별 설치 안내](https://slogs.dev/llm-wiki/plugins)에서 시작합니다.
        1. https://slogs.dev 에 로그인한 뒤 https://slogs.dev/me/settings#slogs-connection-tokens 에서 Agent (MCP) 토큰을 발급합니다.
        2. 사용자가 이미 범위를 지정했다면 그대로 사용합니다. 그렇지 않으면 전역·현재 프로젝트·현재 세션 중 적용 범위를 한 번 선택받습니다.
        3. 호스트의 원격 HTTP MCP 연결에 서버 주소 `https://slogs.dev/mcp`와 `Authorization: Bearer <Agent 토큰>` 형식을 설정합니다. 실제 토큰은 호스트의 비밀 저장소나 보안 입력창에 사용자가 직접 입력합니다. 채팅으로 보내도록 요청하지 않습니다.
        4. 호스트마다 설정 파일과 필드가 다르므로 현재 호스트의 공식 안내를 확인합니다. 평문 저장만 가능하다면 저장 방식과 범위를 설명하고 선택받습니다. 지침·문서·로그·기억에 토큰을 기록하지 않습니다.
        5. 도구를 다시 검색하고 `llm_wiki_instructions`, 작은 `llm_wiki_search` 호출의 성공으로 연결을 확인합니다. 도구 이름이 보이는 것만으로 성공이라 하지 않습니다.
        6. 선택된 지속 지침에 정책 URL https://slogs.dev/prompts/slogs-mcp.ko.md 를 적용합니다. 기존 `SLOGS_MCP_PROMPT` 블록을 교체하고 중복 추가하지 않습니다. 직접 편집할 수 없으면 정확한 위치와 수동 단계를 안내합니다.

        ## 완료와 복구
        연결 성공·정책 적용 범위·검색 확인 결과를 구분해 알립니다. 실패하면 인증·권한·미노출·네트워크 중 확인된 원인과 다음 확인만 안내합니다. 정상 연결 이후에는 이 문서를 매 세션 읽거나 표시하지 않습니다. 토큰 교체·공개·다른 범위 설치를 자동으로 수행하지 않습니다.
        """ + "\n";

    public const string EnglishMarkdown = """
        # Slogs LLM Wiki installation and connection

        Load this document only for a new connection or recovery. Pasting policy text does not connect MCP.

        ## Determine the state first
        1. Find `llm_wiki_instructions` among exposed tools; if absent, discover Slogs through the host's MCP, plugin or connector discovery once.
        2. A successful call means connected. Continue without displaying installation instructions or asking again for credentials or scope.
        3. If discovery finds no tools and no connection is configured, immediately explain the installation steps below. A bare link is insufficient.
        4. If configured but tools are hidden, enable the connection and refresh discovery. Investigate authentication/permission expiry or network failure separately; do not label these states uninstalled or reinstall blindly.
        5. If discovery or state inspection is unavailable, say exactly what could not be checked and ask only for the host and whether a connection is configured. Never ask for secret values.

        ## New connection
        Codex, GitHub Copilot CLI and Claude Code users can [download the plugin and follow the installation commands for their client](https://slogs.dev/llm-wiki/plugins).
        1. Sign in at https://slogs.dev and issue an Agent (MCP) token at https://slogs.dev/me/settings#slogs-connection-tokens.
        2. Reuse an already specified scope; otherwise ask once for global, project or session scope.
        3. Configure a remote HTTP MCP connection with `https://slogs.dev/mcp` and header format `Authorization: Bearer <Agent token>`. Have the user enter the value directly into the host's secret store or secure input. Do not request it in chat.
        4. Verify the current host's official configuration instructions rather than guessing file paths or fields. Explain and obtain a choice if only plaintext storage is available. Never write tokens into instructions, documents, logs or memory.
        5. Refresh discovery and verify successful `llm_wiki_instructions` and a small `llm_wiki_search` call. Visible tool names alone do not prove a working connection.
        6. Apply https://slogs.dev/prompts/slogs-mcp.en.md at the selected persistent scope, replacing the existing `SLOGS_MCP_PROMPT` block without duplicates. If direct editing is unavailable, give the exact location and manual steps.

        ## Completion and recovery
        Report connection, policy scope and search verification separately. On failure explain the confirmed authentication, permission, visibility or network issue and next check. After connection succeeds, do not load or show this guide every session. Never rotate credentials, disclose them or expand installation scope automatically.
        """ + "\n";
}
