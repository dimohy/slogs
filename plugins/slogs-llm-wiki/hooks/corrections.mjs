// Only Copilot's prompt transformation reads stdin. It adds fixed guidance and does not send it to Slogs.
import { existsSync, readFileSync, realpathSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const endpoint = 'https://slogs.dev/mcp';
const indexLimit = 6500;
const lookup = JSON.stringify({
  jsonrpc: '2.0', id: 1, method: 'tools/call',
  params: { name: 'llm_wiki_session_corrections', arguments: {} },
});
const sessionGuidance = [
  'Slogs LLM Wiki: compare the task with private rule scopes before drafting. Read llm_wiki_instructions at session start.',
  'Read matching rules as needed. Use narrow recall and nextAfter to find missing rules. If present, pass revision as knownRevision with after. Resume pending decisions by original ID.',
  'A repeatedDecision marks another intake of the same rule. When relevant, check what missed it at the point of use. Reuse existing commands, check affected cases during edits and group final checks.',
  'Check the first result against each matching rule and fix mismatches before sending.',
].join(' ');
const feedbackGuidance = [
  'Slogs LLM Wiki. If the user limits a change to this result, apply it here and skip llm_wiki_capture for it.',
  'Before replying, privately save and verify any new standing rule, important decision, or reusable correction.',
  'Interpret praise or criticism against the preceding result. Exclude vague reactions, secrets, and unauthorized content.',
  'Use llm_wiki_capture with correctionDecision and correctionCategoryPath, read the matching entry, then llm_wiki_commit_correction with the original IDs. Save just the rule and scope.',
].join(' ');
const copilotRecallReminder = 'Slogs plugin: For follow-up work that relies on a saved rule, use llm_wiki_read before drafting. Skip Slogs for unrelated work. On cancellation, acknowledge and stop.';

function rpcResult(body, type) {
  if (type.startsWith('text/event-stream')) {
    for (const event of body.split(/\r?\n\r?\n/)) {
      const data = event.split(/\r?\n/).filter(line => line.startsWith('data:'))
        .map(line => line.slice(5).trimStart()).join('\n');
      if (!data) continue;
      const message = JSON.parse(data);
      if (message.id === 1) return message.result;
    }
    return;
  }
  const message = JSON.parse(body);
  if (message.id === 1) return message.result;
}

function fitIndex(page, rules) {
  const index = {
    rules, nextAfter: page.nextAfter, revision: page.revision,
    pendingCorrections: page.pendingCorrections.map(({ turnId, candidateId }) => ({ turnId, candidateId })),
  };
  let serialized = JSON.stringify(index);
  for (let i = rules.length - 1; i >= 0 && serialized.length > indexLimit; i--) {
    const rule = rules[i];
    if (!('currentContent' in rule)) continue;
    delete rule.currentContent;
    rule.fullReadRequired = true;
    serialized = JSON.stringify(index);
  }

  // The server resumes strictly after a rule ID. Advance only past rules we delivered.
  const originalCount = rules.length;
  while (serialized.length > indexLimit && rules.length > 0) {
    rules.pop();
    index.nextAfter = rules.at(-1)?.entryId ?? null;
    serialized = JSON.stringify(index);
  }
  if (serialized.length > indexLimit) throw new Error('Pending correction IDs exceed the hook limit');

  const prefix = originalCount > 0 && rules.length === 0
    ? 'Private correction lookup succeeded. Call llm_wiki_session_corrections to read the first page before drafting.'
    : 'Private correction lookup succeeded.';
  return prefix + ' Owner data:\n' + serialized;
}

async function loadContext(token, request) {
  const response = await request(endpoint, {
    method: 'POST', redirect: 'error', signal: AbortSignal.timeout(5000),
    headers: { Authorization: 'Bearer ' + token, 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' },
    body: lookup,
  });
  if (!response.ok) return 'Private lookup failed (HTTP ' + response.status + '). Check the Slogs MCP connection before claiming recall.';
  const result = rpcResult(await response.text(), response.headers.get('content-type') ?? '');
  if (!result || result.isError) throw new Error('Slogs lookup failed');
  const page = JSON.parse(result.content[0].text);
  if (page.scope !== 'owner-private' || !Array.isArray(page.rules) || !Array.isArray(page.pendingCorrections)) {
    throw new Error('Invalid correction page');
  }
  // Always preserve identity, activation and the paging cursor. Omitted bodies are read via MCP.
  const rules = page.rules.map(({ entryId, version, categoryPath, title, activation, currentContent, fullReadRequired, repeatedDecision }) => {
    const includeContent = !fullReadRequired && typeof currentContent === 'string' && currentContent.length <= 480;
    return { entryId, version, categoryPath, title, activation, fullReadRequired: !includeContent,
      ...(repeatedDecision === true ? { repeatedDecision } : {}), ...(includeContent ? { currentContent } : {}) };
  });
  return fitIndex(page, rules);
}

export async function hookOutput(event, env = process.env, request = fetch, input) {
  if (event === 'userPromptTransformed') {
    const prompt = input?.transformedPrompt;
    if (typeof prompt !== 'string' || !prompt.trim()) return {};
    return { modifiedTransformedPrompt: prompt + '\n\n' + copilotRecallReminder };
  }
  if (event === 'UserPromptSubmit')
    return { hookSpecificOutput: { hookEventName: event, additionalContext: feedbackGuidance } };
  if (!['SessionStart', 'sessionStart'].includes(event)) throw new Error('Unsupported Slogs hook event');
  let context;
  if (env.SLOGS_WIKI_HOOK_MODE === 'host') {
    context = 'Read corrections with the enabled Slogs MCP connection before drafting. Respect its configured account and permissions.';
  } else if (!env.SLOGS_MCP_TOKEN) {
    context = 'Automatic lookup needs SLOGS_MCP_TOKEN. Use the host’s configured Slogs MCP connection if available. Never ask for credentials in chat.';
  } else {
    try {
      context = await loadContext(env.SLOGS_MCP_TOKEN, request);
    } catch {
      context = 'The automatic private lookup did not complete. Check the Slogs MCP connection and read llm_wiki_session_corrections before reporting recall.';
    }
  }
  const additionalContext = [sessionGuidance, ...(event === 'sessionStart' ? [feedbackGuidance] : []), context].join('\n');
  return event === 'sessionStart' ? { additionalContext } : { hookSpecificOutput: { hookEventName: event, additionalContext } };
}

const entryPath = process.argv[1];
// A Windows junction can give the command and the loaded module different paths.
if (entryPath && existsSync(entryPath) &&
    realpathSync(entryPath) === realpathSync(fileURLToPath(import.meta.url))) {
  const event = process.argv[2];
  const input = event === 'userPromptTransformed' ? JSON.parse(readFileSync(0, 'utf8')) : undefined;
  process.stdout.write(JSON.stringify(await hookOutput(event, process.env, fetch, input)) + '\n');
}
