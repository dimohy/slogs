# 安装 Slogs LLM Wiki 插件

当你要求智能体修改简报的风格时，它可以修改当前草稿，并将以后编写简报时也适用的规则保存到私有 LLM Wiki 中。下次会话开始时，钩子会在处理第一个请求前读取这些规则。如果你说“仅限这次印刷”，改动就只适用于当前任务。

**[下载 Slogs LLM Wiki 1.0.13（ZIP）](https://slogs.dev/downloads/slogs-llm-wiki-1.0.13.zip)** · 适用于 Codex、GitHub Copilot CLI 和 Claude Code

## 1. 准备令牌

你需要安装 Node.js 18 或更高版本以及所用工具的 CLI。登录 Slogs，在 **设置 → 连接权限** 中选择 **Agent (MCP)**。输入名称，创建连接权限并复制令牌。如果已为同一账号设置 `SLOGS_MCP_TOKEN`，可以继续沿用原来的配置。[打开连接设置](https://slogs.dev/me/settings#slogs-connection-tokens)

首次连接时，请将令牌粘贴到终端中不会显示输入内容的提示框。以下设置只对当前终端和从中启动的应用生效。如果经常使用，可以通过密钥管理工具将同名环境变量传给应用。

**PowerShell**

```powershell
$slogsSecret = Read-Host 'Slogs Agent token' -AsSecureString
$env:SLOGS_MCP_TOKEN = [System.Net.NetworkCredential]::new('', $slogsSecret).Password
$slogsSecret.Dispose()
```

**Bash**

```bash
read -rs -p 'Slogs Agent token: ' SLOGS_MCP_TOKEN
printf '\n'
export SLOGS_MCP_TOKEN
```

## 2. 在所用工具中安装

运行与你的工具对应的命令。从 Slogs 官方市场安装时会自动安装钩子。要安装下载的版本，请在解压后的文件夹中打开终端，将第一行中的 `dimohy/slogs` 替换为 `.`。

**Codex**

```sh
codex plugin marketplace add dimohy/slogs
codex plugin add slogs-llm-wiki@slogs-wiki
```

在桌面应用的 **设置 → 钩子** 中，查看并批准两个 Slogs 钩子。一个在回复前读取个人规则，另一个检查本次会话中可复用的决定。在终端中可使用 `/hooks` 查看。如果已注册 `slogs` 服务器，请用 `codex mcp list` 确认只有一个连接。

**GitHub Copilot CLI**

```sh
copilot plugin marketplace add dimohy/slogs
copilot plugin install slogs-llm-wiki@slogs-wiki
```

启动新的 CLI 会话。使用 `copilot plugin list` 检查安装状态，使用 `copilot mcp list` 检查 `slogs` 连接。

**Claude Code**

```sh
claude plugin marketplace add dimohy/slogs
claude plugin install slogs-llm-wiki@slogs-wiki
```

启动新的 Claude Code 会话，使用 `claude mcp list` 检查 `plugin:slogs-llm-wiki:slogs` 的连接状态。

### 获取更新

- **Claude Code** — 打开 `/plugin`，在 **Marketplaces → slogs-wiki** 中启用自动更新。在交互会话中发出第一条消息后，后台更新最多可能需要 10 分钟才会启动。新版本将在下次启动时生效。如需立即应用，请运行 `/reload-plugins`。[自动更新时间](https://code.claude.com/docs/en/plugins/loading#when-auto-update-runs)
- **GitHub Copilot CLI** — 在用户设置的 `extraKnownMarketplaces` 中找到 `slogs-wiki`，将 `autoUpdate` 设为 `true`。使用不支持自动更新的版本时，可运行 `copilot plugin update slogs-llm-wiki@slogs-wiki`。[插件更新](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-plugin-reference)
- **Codex 桌面版** — 应用启动时会在已注册的 Git 市场中检查更新。要立即更新，请运行 `codex plugin marketplace upgrade slogs-wiki` 并重启应用。更新后请检查 **设置 → 钩子**。即使执行命令没有变化，插件文件的改动也可能使 Codex 要求你重新批准两个钩子。[市场命令](https://learn.chatgpt.com/docs/cli/reference#codex-plugin-marketplace) · [批准钩子](https://learn.chatgpt.com/docs/hooks)

如果原先从 ZIP 安装，请在所用工具中移除 `slogs-llm-wiki@slogs-wiki` 插件和本地 `slogs-wiki` 市场的注册信息，然后运行一次上面的 GitHub 市场安装命令。Slogs 连接权限和私有记忆仍可继续使用。如果只配置了 MCP，也需要先在所用工具中安装一次插件。

## 3. 在下一次会话中验证

1. 请智能体“将社团简报的标题改为《聚会小记》，正文每行以 ◇ 开头”。
2. 确认当前草稿已经修改，智能体已将规则保存为私有记忆并重新读取。
3. 开启新会话，直接要求“写一份社团简报，通知大家下周五召开例会”，不用再提示格式。检查第一版草稿的标题和每行的首字符。

## 钩子读取的内容和适用范围

从 1.0.2 版开始，三种工具都会在会话开始时获取个人规则。钩子在 `https://slogs.dev/mcp` 上调用 `llm_wiki_session_corrections`。从 1.0.12 版开始，如果宿主提供会话 UUID，钩子会据此生成并发送 `conversationId`。智能体沿用这个值，就能在原对话中继续处理尚未完成的更正。没有 UUID 时，钩子会查询本人账号下所有待处理的更正。钩子不会发送原始 UUID、对话原文、工作文件夹名称或文件路径。个人规则仍可跨对话使用。Codex 和 Claude Code 会在每次请求时提醒模型结合上次的结果和反馈进行检查。此提示不会向 Slogs 发送额外请求。Copilot CLI 在会话开始时提供相同的提示，并在用户的电脑上为每次请求附加一句简短提醒，要求重新核对相关规则。

智能体会根据相关规则检查初稿，修正不符合要求的地方后再回复。从 1.0.12 版开始，钩子会读取完整的规则列表，优先选出与工作文件夹相符的规则和通用偏好，再用最近的规则填满剩余空间。这一比对只在用户的电脑上进行。钩子还会传递待处理事项的编号。规则原文和未选中的规则由智能体通过 MCP 读取。当对话中确定了可复用的决定时，智能体会将其与适用范围一起私下保存。钩子本身不会对反馈进行分类或保存。

从 1.0.13 版开始，Claude Code 除了规则标题，还会收到规则正文。会话开始时和对话压缩后，钩子会提供通用偏好（`preference` 分类）的当前正文，最多 9,800 个字符，并说明还有多少条未能放入。对话中用 `llm_wiki_read` 读过的规则，会在压缩后重新读取并提供，最多为最近的 8 条。

如果规则标题中有文件夹名称，且正文写明了该文件夹下的路径，钩子会在智能体执行命令或写入文件后，立即检查该文件夹中是否出现新项目。如果位置不在规则所列范围内，钩子会再次显示规则正文，并提示智能体移动该项目。钩子不会阻止命令，也不会自行移动文件。检查只在用户的电脑上进行，读取正文时只向 Slogs 发送规则 ID。

插件数据文件夹只保存对话中读过的规则 ID，以及规则标题中的文件夹名称。规则正文、对话内容、命令和文件路径既不保存，也不发送。Codex 和 Copilot CLI 的钩子与 1.0.12 版相同。

如果现有 MCP 连接使用其他账号或认证方式，或者组织只允许通过宿主应用访问，请在启动应用前设置环境变量 `SLOGS_WIKI_HOOK_MODE=host`。在此模式下，钩子不会直接连接 Slogs，只会提醒智能体何时通过现有 MCP 进行检查。如需停止自动查询，请停用插件或钩子。仅停用 MCP 工具无法停止钩子独立发起的查询。

如果自动查询失败，智能体会收到通知。请检查相应的应用进程是否收到了令牌，以及现有 MCP 连接能否读取私有列表。

## 卸载

只需运行与你的工具对应的一条命令，然后开启新会话。

```sh
codex plugin remove slogs-llm-wiki@slogs-wiki
copilot plugin uninstall slogs-llm-wiki@slogs-wiki
claude plugin uninstall slogs-llm-wiki@slogs-wiki
```

有关安装格式和钩子执行时机，请参阅官方文档。[Codex 插件](https://developers.openai.com/plugins/build/plugins) · [GitHub Copilot CLI 插件](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-plugin-reference) · [Claude Code 插件](https://code.claude.com/docs/en/plugins-reference)
