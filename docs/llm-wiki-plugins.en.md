# Install the Slogs LLM Wiki plugin

When you ask your agent to change the style of a newsletter, it can revise the current draft and save the reusable rule in your private LLM Wiki. A hook retrieves your preferences before the first task in the next session. Instructions such as “for this print run only” apply to that task alone.

**[Download Slogs LLM Wiki 1.0.13 (ZIP)](https://slogs.dev/downloads/slogs-llm-wiki-1.0.13.zip)** · For Codex, GitHub Copilot CLI and Claude Code

## 1. Set up your token

You need Node.js 18 or later and the CLI for your tool. Sign in to Slogs, open **Settings → Connection permissions** and select **Agent (MCP)**. Name the connection, create it and copy the token. If you already use `SLOGS_MCP_TOKEN` for this account, keep your current setting. [Open connection settings](https://slogs.dev/me/settings#slogs-connection-tokens)

The first time you connect, paste the token into the hidden terminal prompt. These commands apply to the current terminal and apps you launch from it. For regular use, your secrets manager can pass the same environment variable to the app.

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

## 2. Install the plugin in your tool

Run the commands for your tool. Installing from the Slogs marketplace also installs the hooks. To install the downloaded version instead, extract the ZIP, open that folder in a terminal and replace `dimohy/slogs` on the first line with `.`.

**Codex**

```sh
codex plugin marketplace add dimohy/slogs
codex plugin add slogs-llm-wiki@slogs-wiki
```

In the desktop app, open **Settings → Hooks**. Review and approve the two Slogs hooks for reading your preferences before a response and checking for reusable decisions in the conversation. In the terminal, use `/hooks`. If you already added a `slogs` server, use `codex mcp list` to check that it appears only once.

**GitHub Copilot CLI**

```sh
copilot plugin marketplace add dimohy/slogs
copilot plugin install slogs-llm-wiki@slogs-wiki
```

Start a new CLI session. Run `copilot plugin list` to check the installation and `copilot mcp list` to check the `slogs` connection.

**Claude Code**

```sh
claude plugin marketplace add dimohy/slogs
claude plugin install slogs-llm-wiki@slogs-wiki
```

Start a new Claude Code session. Run `claude mcp list` and check the status of `plugin:slogs-llm-wiki:slogs`.

### Updates

- **Claude Code** — Open `/plugin` and enable automatic updates under **Marketplaces → slogs-wiki**. Background updates can start up to ten minutes after your first message in an interactive session. The new version takes effect at the next launch. Use `/reload-plugins` to load it sooner. [Update timing](https://code.claude.com/docs/en/plugins/loading#when-auto-update-runs)
- **GitHub Copilot CLI** — In your user settings, set `autoUpdate` to `true` in the `slogs-wiki` entry under `extraKnownMarketplaces`. For versions without automatic updates, run `copilot plugin update slogs-llm-wiki@slogs-wiki`. [Plugin updates](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-plugin-reference)
- **Codex desktop** — The app checks registered Git marketplaces at launch. To update now, run `codex plugin marketplace upgrade slogs-wiki` and restart the app. Review **Settings → Hooks** after updating. Codex may ask you to approve both hooks again when plugin files change, even if the commands stay the same. [Marketplace commands](https://learn.chatgpt.com/docs/cli/reference#codex-plugin-marketplace) · [Hook approvals](https://learn.chatgpt.com/docs/hooks)

To switch from a ZIP installation, remove `slogs-llm-wiki@slogs-wiki` and the local `slogs-wiki` marketplace from your tool, then run the GitHub marketplace commands above once. Your Slogs connection and private memories are preserved. If you only configured MCP, install the plugin once in your tool.

## 3. Try it in a new session

1. Ask the agent to change the club newsletter title to “Club Notes” and start every line of the body with ◇.
2. Check that the current draft changed and that the agent saved and read back the rule privately.
3. In a new session, ask for a club newsletter announcing next Friday’s meeting. Leave out the style instructions and check the title and first character of each line in the first draft.

## What the hooks read

Since 1.0.2, all three tools retrieve personal rules at session start. The hook calls `llm_wiki_session_corrections` at `https://slogs.dev/mcp`. Since 1.0.12, it derives a `conversationId` from a session UUID supplied by the host. The agent passes the same value to resume unfinished corrections in the original conversation. Without a UUID, the hook retrieves pending work for the whole account. It never sends the original UUID, conversation text, working folder name or file paths. Personal rules remain available across conversations. Codex and Claude Code also remind the model to review each new request alongside the previous result. This reminder makes no extra Slogs request. Copilot CLI supplies it at session start and also adds a short reminder to recheck matching rules to each request, on your computer.

The agent checks its first result against relevant rules and corrects any mismatch. Since 1.0.12, the hook reads the full rule list. It selects rules that match your working folder and general preferences first, then fills the remaining space with recent rules. The comparison happens only on your computer. The hook also provides open intake IDs. The agent uses MCP to read the full text and any rules that were not selected. When you agree on a reusable decision, the agent records it privately with its scope. The hook does not classify or save feedback.

Since 1.0.13, Claude Code also receives the text of your rules, not just their titles. At session start and right after compaction, the hook delivers the current text of your general preferences (the `preference` category), up to 9,800 characters, and says how many rules did not fit. After compaction, it reads up to eight of the rules most recently opened with `llm_wiki_read` again.

If a rule's title names a folder and its text shows a path in that folder, the hook checks for new items there right after the agent runs a command or writes a file. If an item is in a place the rule does not mention, the hook shows the rule again and asks the agent to move it. It never blocks the command or moves files itself. The check runs on your computer, and only the rule ID is sent to Slogs to read the text.

The plugin data folder keeps only the IDs of rules read in the conversation and the folder names found in rule titles. Rule texts, conversation text, commands and file paths are neither stored there nor sent. The Codex and Copilot CLI hooks are the same as in 1.0.12.

If your MCP connection uses a different account or authentication method, or your organization requires access through the host, set `SLOGS_WIKI_HOOK_MODE=host` before starting the app. The hook will prompt the agent to use your existing MCP connection without contacting Slogs directly. To stop automatic lookups, disable the plugin or hooks. Disabling MCP tools alone leaves independent hook lookups running.

If automatic lookup fails, the agent receives a failure notice. Check that the tool’s process has access to the token and that your existing MCP connection can read the private list.

## Uninstall

Run the one command for your tool, then start a new session.

```sh
codex plugin remove slogs-llm-wiki@slogs-wiki
copilot plugin uninstall slogs-llm-wiki@slogs-wiki
claude plugin uninstall slogs-llm-wiki@slogs-wiki
```

See the official guides for installation formats and hook timing. [Codex plugins](https://developers.openai.com/plugins/build/plugins) · [GitHub Copilot CLI plugins](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-plugin-reference) · [Claude Code plugins](https://code.claude.com/docs/en/plugins-reference)
