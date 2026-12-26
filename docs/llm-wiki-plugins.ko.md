# Slogs LLM Wiki 플러그인 설치

작업 중 “소식지는 이런 스타일로 바꿔줘”라고 하면 에이전트가 현재 초안을 고치고, 같은 종류의 작업에 다시 쓸 기준을 비공개 LLM Wiki에 저장할 수 있습니다. 다음 세션에서는 훅이 첫 요청을 처리하기 전에 저장된 기준을 불러옵니다. “이번 인쇄본만”처럼 한 번으로 한정한 요청은 해당 작업에만 적용합니다.

**[Slogs LLM Wiki 플러그인 1.0.13 다운로드 (ZIP)](https://slogs.dev/downloads/slogs-llm-wiki-1.0.13.zip)** · Codex, GitHub Copilot CLI, Claude Code 공용

## 1. 토큰 준비

Node.js 18 이상과 사용할 제품의 CLI가 필요합니다. Slogs에 로그인하고 **설정 → 연결 권한**에서 `Agent (MCP)`를 선택하세요. 이름을 입력하고 **연결 권한 만들기 → 권한 복사**를 누릅니다. 이미 같은 계정의 `SLOGS_MCP_TOKEN`으로 연결했다면 기존 설정을 사용하세요. [Slogs 연결 권한 열기](https://slogs.dev/me/settings#slogs-connection-tokens)

처음 연결할 때는 터미널의 숨김 입력창에 토큰을 붙여 넣습니다. 아래 방법은 현재 터미널과 여기에서 시작한 앱에만 적용됩니다. 매번 입력하는 일을 줄이려면 사용 중인 비밀 관리 도구에서 같은 이름의 환경 변수를 앱에 전달하세요.

**PowerShell**

```powershell
$slogsSecret = Read-Host 'Slogs Agent 토큰' -AsSecureString
$env:SLOGS_MCP_TOKEN = [System.Net.NetworkCredential]::new('', $slogsSecret).Password
$slogsSecret.Dispose()
```

**Bash**

```bash
read -rs -p 'Slogs Agent token: ' SLOGS_MCP_TOKEN
printf '\n'
export SLOGS_MCP_TOKEN
```

## 2. 원하는 제품에 설치

공식 Slogs 마켓플레이스에서 플러그인을 한 번 설치하면 훅도 함께 설치됩니다. 아래에서 사용하는 제품의 명령을 실행하세요. ZIP으로 설치하려면 압축을 푼 폴더에서 첫 줄의 `dimohy/slogs`를 `.`으로 바꾸세요. ZIP 설치는 다운로드한 버전을 사용합니다.

**Codex**

```sh
codex plugin marketplace add dimohy/slogs
codex plugin add slogs-llm-wiki@slogs-wiki
```

데스크톱 앱의 **설정 → 훅**에서 **답변 전에 Slogs에서 내 교정 기준 읽기**와 **이번 대화에서 다시 쓸 판단 확인**을 검토하고 승인하세요. 터미널에서는 `/hooks`에서 같은 항목을 검토할 수 있습니다. 기존에 `slogs` 서버를 등록했다면 `codex mcp list`에서 연결이 하나인지 확인할 수 있습니다.

**GitHub Copilot CLI**

```sh
copilot plugin marketplace add dimohy/slogs
copilot plugin install slogs-llm-wiki@slogs-wiki
```

새 CLI 세션을 시작합니다. `copilot plugin list`에서 설치 상태를, `copilot mcp list`에서 `slogs` 연결을 확인할 수 있습니다.

**Claude Code**

```sh
claude plugin marketplace add dimohy/slogs
claude plugin install slogs-llm-wiki@slogs-wiki
```

새 Claude Code 세션을 시작합니다. `claude mcp list`에서 `plugin:slogs-llm-wiki:slogs`의 연결 상태를 확인할 수 있습니다.

### 새 버전 받기

- **Claude Code**에서는 `/plugin`을 열고 **Marketplaces → slogs-wiki**에서 자동 업데이트를 켭니다. 대화형 세션에서 첫 메시지를 보낸 뒤 백그라운드 갱신을 시작하기까지 최대 10분이 걸릴 수 있습니다. 갱신된 버전은 다음 실행에 적용됩니다. 열린 세션에 바로 적용하려면 `/reload-plugins`를 실행합니다. [Claude Code 자동 갱신 시점](https://code.claude.com/docs/en/plugins/loading#when-auto-update-runs)
- **GitHub Copilot CLI**에서는 사용자 설정의 `extraKnownMarketplaces`에서 `slogs-wiki` 항목의 `autoUpdate`를 `true`로 켭니다. 자동 업데이트를 지원하지 않는 버전에서는 `copilot plugin update slogs-llm-wiki@slogs-wiki`로 새 버전을 받을 수 있습니다. [Copilot CLI 플러그인 업데이트](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-plugin-reference)
- **Codex 데스크톱**은 앱을 시작할 때 등록된 Git 마켓플레이스에서 새 버전을 확인합니다. 바로 받으려면 `codex plugin marketplace upgrade slogs-wiki`를 실행한 뒤 앱을 다시 시작하세요. 새 버전을 받으면 **설정 → 훅**을 확인하세요. 실행 명령이 같아도 플러그인 파일이 바뀌면 Codex가 두 훅의 실행 승인을 다시 요청할 수 있습니다. [Codex 마켓플레이스 명령](https://learn.chatgpt.com/docs/cli/reference#codex-plugin-marketplace) · [Codex 훅 승인](https://learn.chatgpt.com/docs/hooks)

이전에 ZIP으로 설치했다면 사용 중인 제품에서 `slogs-llm-wiki@slogs-wiki` 플러그인과 로컬 `slogs-wiki` 마켓플레이스 등록을 제거하고, 위 GitHub 마켓플레이스 명령을 한 번 실행합니다. Slogs 연결 권한과 비공개 기억은 계속 사용할 수 있습니다. MCP만 등록한 경우에도 처음 한 번은 해당 제품에서 플러그인을 설치합니다.

## 3. 다음 세션에서 확인

1. “동아리 소식지 제목은 ‘모임 쪽지’로 바꿔줘. 본문 각 줄은 ◇로 시작해줘”라고 요청하세요.
2. 현재 초안이 바뀌었는지, 에이전트가 해당 기준을 비공개로 저장하고 다시 읽었는지 확인하세요.
3. 새 세션에서 스타일을 언급하지 말고 “다음 금요일 정기 모임을 알리는 동아리 소식지 공지를 써줘”라고 요청하세요. 첫 초안의 제목과 줄머리를 확인하면 됩니다.

## 훅이 읽는 정보와 적용 범위

1.0.2부터 세 제품 모두 세션을 시작할 때 `https://slogs.dev/mcp`에서 `llm_wiki_session_corrections`를 호출해 개인 기준을 조회합니다.

1.0.12부터 호스트가 세션 UUID를 제공하면 훅이 이 값으로 별도의 `conversationId`를 만들어 보냅니다. 에이전트가 같은 값을 계속 쓰면 중단한 교정을 원래 대화에서 이어갈 수 있습니다. 세션 UUID가 없으면 대화를 구분하지 않고 본인 계정의 미처리 교정을 조회합니다. 호스트의 원래 UUID, 대화 원문, 작업 폴더 이름과 파일 경로는 보내지 않습니다. 저장된 개인 기준은 다른 대화에서도 조회할 수 있습니다.

Codex와 Claude Code는 요청마다 직전 결과와 피드백을 함께 살피라는 짧은 안내를 모델에 전달합니다. 이때 Slogs를 다시 호출하지 않습니다. Copilot CLI에는 같은 안내를 세션을 시작할 때 전달하고, 요청마다 관련 기준을 다시 확인하라는 짧은 문구를 사용자의 컴퓨터에서 덧붙입니다.

에이전트는 첫 결과를 관련 기준과 대조하고, 어긋난 부분을 고쳐 보냅니다. 1.0.12부터 훅은 기준 목록을 끝까지 읽은 뒤, 작업 폴더 이름과 맞는 기준과 공통 선호를 먼저 고르고 남는 자리에 최근 기준을 담습니다. 이 비교는 사용자의 컴퓨터에서만 이루어집니다. 처리 중인 접수 번호도 함께 전달합니다. 기준 원문과 이번에 담지 못한 기준은 에이전트가 MCP로 읽습니다. 대화에서 다시 쓸 만한 판단이 확정되면 에이전트가 그 판단과 적용 범위를 비공개로 접수하고 저장합니다. 훅은 피드백을 분류하거나 직접 저장하지 않습니다.

1.0.13부터 Claude Code에서는 기준의 제목뿐 아니라 본문도 받습니다. 세션을 시작할 때와 대화가 압축된 직후에 공통 선호(`preference` 분류)의 현재 본문을 최대 9,800자까지 전달하고, 다 담지 못하면 남은 개수를 알려 줍니다. 대화 중에 `llm_wiki_read`로 읽은 기준은 압축된 뒤 최근 8개까지 다시 읽어 전달합니다.

기준 제목에 폴더 이름이 있고 본문에 그 폴더의 경로가 있으면, 에이전트가 명령을 실행하거나 파일을 쓴 직후 그 폴더에 새 항목이 생겼는지 확인합니다. 기준에 없는 위치라면 본문을 다시 보여 주고 옮기도록 안내합니다. 실행을 막거나 파일을 직접 옮기지는 않습니다. 이 확인은 사용자의 컴퓨터에서 이루어지고, 본문을 읽을 때 기준의 ID만 Slogs로 보냅니다.

플러그인 데이터 폴더에는 대화에서 읽은 기준의 ID와 기준 제목에 나온 폴더 이름만 저장합니다. 기준 본문, 대화 내용, 명령과 파일 경로는 저장하거나 보내지 않습니다. Codex와 Copilot CLI의 훅은 1.0.12와 같습니다.

기존 MCP 연결이 다른 계정이나 별도 인증 방식을 사용하거나, 조직에서 호스트를 통한 접근만 허용한다면 **실행 전에** `SLOGS_WIKI_HOOK_MODE=host`를 환경 변수로 설정하세요. 이 모드에서는 훅이 직접 접속하지 않고 에이전트에 기존 MCP로 확인할 시점을 알려 줍니다. 자동 조회를 끄려면 플러그인이나 훅을 비활성화하세요. MCP 도구만 끄면 독립적으로 실행되는 훅의 조회는 계속됩니다.

자동 조회가 실패하면 에이전트에 실패 상태가 전달됩니다. 이때 토큰이 해당 제품 프로세스에 전달됐는지, 기존 MCP로 비공개 목록을 읽을 수 있는지 확인하세요.

## 제거

사용 중인 제품에 해당하는 명령 하나를 실행하고 새 세션을 시작하세요.

```sh
codex plugin remove slogs-llm-wiki@slogs-wiki
copilot plugin uninstall slogs-llm-wiki@slogs-wiki
claude plugin uninstall slogs-llm-wiki@slogs-wiki
```

제품별 설치 형식과 훅 실행 시점은 각 공식 문서에서 확인할 수 있습니다. [Codex 플러그인](https://developers.openai.com/plugins/build/plugins) · [GitHub Copilot CLI 플러그인](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-plugin-reference) · [Claude Code 플러그인](https://code.claude.com/docs/en/plugins-reference)
