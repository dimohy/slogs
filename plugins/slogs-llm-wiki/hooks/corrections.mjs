// Only a domain-separated ID derived from a native UUID can leave the host.
// Never forward user prompts, transcripts, local paths or the original host ID.
// The working folder is compared with rule metadata inside this process only.
import { createHash } from 'node:crypto';
import { existsSync, readFileSync, realpathSync } from 'node:fs';
import { isatty } from 'node:tty';
import { fileURLToPath } from 'node:url';

const endpoint = 'https://slogs.dev/mcp';
// Codex cuts a hook result near 10,000 UTF-8 bytes and Claude near 10,000 characters.
// Korean takes three bytes per character, so budget the whole context in bytes.
const contextLimit = 9500;
const maxPages = 20;
const bytes = text => Buffer.byteLength(text, 'utf8');
const lookup = args => JSON.stringify({
  jsonrpc: '2.0', id: 1, method: 'tools/call',
  params: { name: 'llm_wiki_session_corrections', arguments: args },
});
function conversationKey(env, input) {
  // The host names this exact session on stdin. An inherited variable may belong to another.
  const id = input?.session_id ?? input?.sessionId ?? env.CODEX_THREAD_ID;
  if (typeof id !== 'string' || !/^[a-f\d]{8}-(?:[a-f\d]{4}-){3}[a-f\d]{12}$/i.test(id) || !/[1-9a-f]/i.test(id)) return;
  const hex = createHash('sha256').update('slogs:conversation:v1:' + id.toLowerCase()).digest('hex');
  return [hex.slice(0, 8), hex.slice(8, 12), '8' + hex.slice(13, 16),
    'a' + hex.slice(17, 20), hex.slice(20, 32)].join('-');
}
const sessionGuidance = [
  'Slogs LLM Wiki: compare the task with private rule scopes before drafting. Read llm_wiki_instructions at session start.',
  'Startup lists only a selection of rules. Read each matching rule with llm_wiki_read. Use narrow recall for other topics, or scan llm_wiki_session_corrections with indexOnly from its first page. Resume pending decisions by original ID.',
  'With a complete same-scope index, also after compaction, refresh with indexOnly, knownRevision and changesOnly instead of a new scan. Always recheck pendingCorrections. Reuse a reviewId only within the same task and conversation. Reassess changed or repeated rules.',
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

const normalized = text => String(text ?? '').normalize('NFKC').toLowerCase().replace(/[^\p{L}\p{N}]/gu, '');
const segments = rule => rule.categoryPath.split('/').map(normalized);

// The first category names the project, except under a shared "project" root.
function owner(rule) {
  const [first, second] = segments(rule);
  return /^projects?$/.test(first) ? second : first;
}

// Rules are ordered by change date, so the newest ones usually belong to another
// project. Match the working folder here and never send its name or path.
function projectRules(rules, cwd) {
  const folders = typeof cwd === 'string' ? cwd.split(/[\\/]+/).map(normalized).filter(Boolean).reverse() : [];
  if (!folders.length) return [];
  // Find the project first. Inside docs or a worktree, that is a folder above.
  const owners = new Set(rules.map(owner));
  const name = folders.find(folder => owners.has(folder)) ?? folders[0];
  const filed = rules.filter(rule => segments(rule).includes(name));
  // Short folder names such as src would match unrelated text.
  const mentioned = name.length < 5 ? [] : rules.filter(rule => !filed.includes(rule) &&
    [rule.title, rule.activation?.useWhen, rule.activation?.scope].some(text => normalized(text).includes(name)));
  return [...filed, ...mentioned];
}

function selectRules({ rules, total, pendingCorrections, abandonedCorrections, complete }, cwd, budget) {
  const project = projectRules(rules, cwd);
  const chosen = new Set(project);
  const preferences = rules.filter(rule => !chosen.has(rule) && /^preferences?$/.test(segments(rule)[0]));
  preferences.forEach(rule => chosen.add(rule));
  const groups = { project, preferences, recent: rules.filter(rule => !chosen.has(rule)) };
  const ids = list => list.map(({ turnId, candidateId }) => ({ turnId, candidateId }));
  const index = {
    total, complete, matchedProject: project.length > 0,
    delivered: Object.fromEntries(Object.entries(groups).map(([name, list]) => [name, '000/' + list.length])),
    project: [], preferences: [], recent: [], pendingCorrections: ids(pendingCorrections),
    ...(abandonedCorrections.length ? { abandonedCorrections: ids(abandonedCorrections) } : {}),
  };
  let left = budget - bytes(JSON.stringify(index));
  const fill = (name, share) => {
    let allowance = Math.min(left, share);
    while (index[name].length < groups[name].length) {
      const { entryId, categoryPath, title, activation, repeatedDecision } = groups[name][index[name].length];
      const row = { entryId, categoryPath, title, ...(activation?.useWhen ? { useWhen: activation.useWhen } : {}),
        ...(repeatedDecision === true ? { repeatedDecision } : {}) };
      const size = bytes(JSON.stringify(row)) + 1;
      if (size > allowance) return;
      index[name].push(row);
      allowance -= size;
      left -= size;
    }
  };
  // Reserve room for global preferences, then give unused space to the project
  // and finally to recent rules, whose scope may use a name the folder lacks.
  fill('project', left * 0.6);
  fill('preferences', left);
  fill('project', left);
  fill('recent', left);
  for (const name of Object.keys(groups)) index.delivered[name] = index[name].length + '/' + groups[name].length;
  return JSON.stringify(index);
}

async function loadContext(token, request, conversationId, cwd, budget) {
  // One deadline for all pages keeps the hook inside the host's 10 second limit.
  const signal = AbortSignal.timeout(7000);
  const scan = { rules: [], complete: false };
  let after, revision;
  for (let count = 0; count < maxPages; count++) {
    let page;
    try {
      const response = await request(endpoint, {
        method: 'POST', redirect: 'error', signal,
        headers: { Authorization: 'Bearer ' + token, 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' },
        body: lookup({ indexOnly: true, conversationId, ...(after ? { after, knownRevision: revision } : {}) }),
      });
      if (!response.ok) {
        if (!after) return 'Private lookup failed (HTTP ' + response.status + '). Check the Slogs MCP connection before claiming recall.';
        break;
      }
      const result = rpcResult(await response.text(), response.headers.get('content-type') ?? '');
      if (!result || result.isError) throw new Error('Slogs lookup failed');
      page = JSON.parse(result.content[0].text);
      if (page.scope !== 'owner-private' || !Array.isArray(page.rules) || !Array.isArray(page.pendingCorrections))
        throw new Error('Invalid correction page');
    } catch (error) {
      // Rules changed or time ran out midway. Deliver what was read, marked incomplete.
      if (after) break;
      throw error;
    }
    if (!after) {
      revision = page.revision;
      Object.assign(scan, { total: page.total, pendingCorrections: page.pendingCorrections,
        abandonedCorrections: page.abandonedCorrections ?? [] });
    }
    scan.rules.push(...page.rules);
    if (page.nextAfter === null) { scan.complete = true; break; }
    if (page.nextAfter === after) break;
    after = page.nextAfter;
  }
  const status = scan.complete ? 'Private correction lookup succeeded.'
    : 'Private correction lookup is incomplete. Read the remaining rules with llm_wiki_session_corrections before claiming recall.';
  const abandoned = scan.abandonedCorrections.length
    ? ' abandonedCorrections come from ended conversations. Finish relevant ones with their original IDs and without conversationId.' : '';
  const prefix = status + abandoned + ' Owner data:\n';
  return prefix + selectRules(scan, cwd, budget - bytes(prefix));
}

export async function hookOutput(event, env = process.env, request = fetch, input) {
  const conversationId = conversationKey(env, input);
  const scope = conversationId ? 'Use conversationId=' + conversationId +
    ' for Slogs instructions, capture, pending, correction, review and progress calls throughout this conversation.' : '';
  if (event === 'userPromptTransformed') {
    const prompt = input?.transformedPrompt;
    if (typeof prompt !== 'string' || !prompt.trim()) return {};
    return { modifiedTransformedPrompt: prompt + '\n\n' + [copilotRecallReminder, scope].filter(Boolean).join(' ') };
  }
  if (event === 'UserPromptSubmit')
    return { hookSpecificOutput: { hookEventName: event, additionalContext: feedbackGuidance } };
  if (!['SessionStart', 'sessionStart'].includes(event)) throw new Error('Unsupported Slogs hook event');
  const parts = [sessionGuidance, scope, ...(event === 'sessionStart' ? [feedbackGuidance] : [])].filter(Boolean);
  let context;
  if (env.SLOGS_WIKI_HOOK_MODE === 'host') {
    context = 'Read corrections with the enabled Slogs MCP connection before drafting. Respect its configured account and permissions.';
  } else if (!env.SLOGS_MCP_TOKEN) {
    context = 'Automatic lookup needs SLOGS_MCP_TOKEN. Use the host’s configured Slogs MCP connection if available. Never ask for credentials in chat.';
  } else {
    try {
      context = await loadContext(env.SLOGS_MCP_TOKEN, request, conversationId, input?.cwd,
        contextLimit - bytes(parts.join('\n') + '\n'));
    } catch {
      context = 'The automatic private lookup did not complete. Check the Slogs MCP connection and read llm_wiki_session_corrections before reporting recall.';
    }
  }
  const additionalContext = [...parts, context].join('\n');
  return event === 'sessionStart' ? { additionalContext } : { hookSpecificOutput: { hookEventName: event, additionalContext } };
}

// Explicit local operation for hosts retaining a complete profile index. Never
// put it in a startup hook or persist a private index in the plugin directory.
export function applyIndexChanges(index, delta) {
  const valid = page => page?.scope === 'owner-private' && page.nextAfter === null &&
    /^[a-f0-9]{64}$/.test(page.revision) && Array.isArray(page.rules) && Number.isInteger(page.total);
  if (!valid(index) || !valid(delta) || index.revision !== delta.baseRevision ||
      index.categoryPath !== delta.categoryPath || index.total !== index.rules.length ||
      !Array.isArray(delta.removedEntryIds) || !Array.isArray(delta.positions) ||
      !Array.isArray(delta.pendingCorrections) || delta.positions.length !== delta.rules.length ||
      delta.unchanged !== (index.revision === delta.revision) ||
      (delta.unchanged && (delta.rules.length || delta.removedEntryIds.length)))
    throw Error('SESSION_DELTA_BASE_MISMATCH');
  const previous = new Map(index.rules.map(rule => [rule.entryId, rule]));
  const replaced = new Set(delta.removedEntryIds);
  if (previous.size !== index.total || replaced.size !== delta.removedEntryIds.length ||
      delta.removedEntryIds.some(id => !previous.has(id))) throw Error('SESSION_DELTA_INVALID_ID');
  for (const rule of delta.rules) {
    if (!rule.entryId || !rule.version || replaced.has(rule.entryId)) throw Error('SESSION_DELTA_INVALID_ID');
    replaced.add(rule.entryId);
  }
  const rules = index.rules.filter(rule => !replaced.has(rule.entryId));
  for (const [i, pos] of delta.positions.entries()) {
    if (!Number.isInteger(pos) || pos < 0 || pos > rules.length || (i && pos <= delta.positions[i - 1]))
      throw Error('SESSION_DELTA_INVALID_POSITION');
    rules.splice(pos, 0, delta.rules[i]);
  }
  if (rules.length !== delta.total) throw Error('SESSION_DELTA_INVALID_COUNT');
  return { scope: delta.scope, categoryPath: delta.categoryPath, revision: delta.revision,
    total: rules.length, rules, pendingCorrections: delta.pendingCorrections, nextAfter: null };
}

const entryPath = process.argv[1];
// A Windows junction can give the command and the loaded module different paths.
if (entryPath && existsSync(entryPath) &&
    realpathSync(entryPath) === realpathSync(fileURLToPath(import.meta.url))) {
  const event = process.argv[2];
  // Touching process.stdin makes a Unix pipe non-blocking, so a late write fails with EAGAIN.
  const raw = event === 'UserPromptSubmit' || isatty(0) ? '' : readFileSync(0, 'utf8');
  let input;
  if (raw.trim()) {
    try { input = JSON.parse(raw); }
    catch (error) {
      if (!(error instanceof SyntaxError)) throw error;
      // JSON.parse error messages can include private hook input.
      throw Error('SLOGS_HOOK_INPUT_INVALID');
    }
  }
  const output = event === 'ApplyIndexChanges' ? applyIndexChanges(input.index, input.delta) :
    await hookOutput(event, process.env, fetch, input);
  process.stdout.write(JSON.stringify(output) + '\n');
}
