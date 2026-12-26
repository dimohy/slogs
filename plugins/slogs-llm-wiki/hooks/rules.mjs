// Claude only. corrections.mjs lists rule titles; this hook delivers rule texts,
// because a title alone was often not opened and compaction drops texts already read.
// Only fixed arguments and rule IDs issued by Slogs leave the host. Prompts, commands,
// paths, transcripts and the host session ID never do. The local state in the plugin data
// folder holds rule IDs and the folder names that rule titles mention, never rule texts.
import { createHash } from 'node:crypto';
import { appendFileSync, existsSync, mkdirSync, readdirSync, readFileSync, realpathSync, renameSync, statSync, utimesSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const endpoint = 'https://slogs.dev/mcp';
// Claude replaces a hook string above 10,000 characters with a file path and a preview.
const contextLimit = 9800;
// Twelve rules per page, far more than the text limit can hold.
const maxPages = 5;
// llm_wiki_read accepts one entry and seven additional ones.
const maxReads = 8;
const uuid = '[a-f\\d]{8}-(?:[a-f\\d]{4}-){3}[a-f\\d]{12}';
const introduction = [
  'Slogs LLM Wiki: current text of the owner’s own rules. They apply to every message and action in this session, not only to the first reply.',
  'Before creating, moving or deleting files, running heavy work, deploying, publishing, delegating or reporting progress, check the matching rule here and follow it. The current user request comes first.',
  'When you delegate work, copy the matching rules into the prompt, because a helper does not receive this text.',
].join(' ');

// Same transport rules as corrections.mjs. That file stays untouched, so Codex keeps
// the hook its owner already approved.
async function call(token, request, signal, name, args) {
  const response = await request(endpoint, {
    method: 'POST', redirect: 'error', signal,
    headers: { Authorization: 'Bearer ' + token, 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' },
    body: JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/call', params: { name, arguments: args } }),
  });
  if (!response.ok) throw new LookupError('HTTP ' + response.status);
  const body = await response.text();
  const messages = (response.headers.get('content-type') ?? '').startsWith('text/event-stream')
    ? body.split(/\r?\n\r?\n/).map(event => event.split(/\r?\n/).filter(line => line.startsWith('data:'))
      .map(line => line.slice(5).trimStart()).join('\n')).filter(Boolean)
    : [body];
  const result = messages.map(message => JSON.parse(message)).find(message => message.id === 1)?.result;
  if (!result || result.isError) throw new LookupError('Slogs rejected the lookup');
  return result.content[0].text;
}
// Its message is safe to show. Other errors may quote private data.
class LookupError extends Error {}
const reasonOf = error => error instanceof LookupError ? error.message : typeof error.code === 'string' ? error.code : error.name;

async function preferences(token, request, signal) {
  const rules = [];
  let after, revision;
  for (let count = 0; count < maxPages; count++) {
    let page;
    try {
      page = JSON.parse(await call(token, request, signal, 'llm_wiki_session_corrections',
        { categoryPath: 'preference', ...(after ? { after, knownRevision: revision } : {}) }));
      if (page.scope !== 'owner-private' || !Array.isArray(page.rules)) throw new LookupError('Invalid rule page');
    } catch (error) {
      // Rules may change between pages. Deliver the ones already read and name the cause.
      if (!after) throw error;
      return { rules, complete: false, cause: reasonOf(error) };
    }
    revision ??= page.revision;
    rules.push(...page.rules);
    if (page.nextAfter === null) return { rules, complete: true };
    after = page.nextAfter;
  }
  return { rules, complete: false };
}

const block = ({ title, activation, content }) => ['## ' + title,
  ...(activation?.scope ? ['scope: ' + activation.scope] : []),
  ...(activation?.avoidWhen ? ['except: ' + activation.avoidWhen] : []), content].join('\n');

// Server order puts repeated rules first. Bodies come before titles, because a listed
// title was often not opened. The last line says how many rules are missing.
function compose(heading, rules, complete = true, cause = '') {
  const parts = [heading], delivered = [], titles = [];
  // Room for the closing list heading and its count.
  let left = contextLimit - heading.length - 250;
  for (const rule of rules) {
    const text = rule.content && block(rule);
    if (!text || text.length + 2 > left) { titles.push(rule); continue; }
    parts.push(text);
    delivered.push(rule.entryId);
    left -= text.length + 2;
  }
  if (titles.length || !complete) {
    const lines = [];
    for (const { entryId, title } of titles) {
      const line = '- ' + entryId + ' ' + title;
      if (line.length + 1 > left) break;
      lines.push(line);
      left -= line.length + 1;
    }
    parts.push('Not included here: ' + (complete ? titles.length : 'at least ' + (titles.length + 1)) + ' more stored rules' + (cause && ' (the lookup stopped: ' + cause + ')') + (lines.length ? ', starting with these titles' : '') +
      '. Before other kinds of work, find the matching rule with llm_wiki_search and open it with llm_wiki_read.' + lines.map(line => '\n' + line).join(''));
  }
  return { text: parts.join('\n\n'), delivered };
}

const preferenceContext = ({ rules, complete, cause }) =>
  compose(introduction, rules.map(rule => ({ ...rule, content: rule.currentContent })), complete, cause);

function stateFile(env, input, kind, agent = '') {
  if (!env.CLAUDE_PLUGIN_DATA || !input?.session_id) throw new Error('SLOGS_HOOK_STATE_UNAVAILABLE');
  const key = createHash('sha256').update('slogs:' + kind + ':v1:' + input.session_id + ':' + agent).digest('hex');
  return join(env.CLAUDE_PLUGIN_DATA, kind, key.slice(0, 32));
}
const readsFile = (env, input) => stateFile(env, input, 'rule-reads', input?.agent_id);
const foldersFile = (env, input) => stateFile(env, input, 'rule-folders');
// Newest first. Reads are appended, because parallel hooks would overwrite each other.
const readIds = file => existsSync(file) ? [...new Set(readFileSync(file, 'utf8').split('\n').filter(Boolean).reverse())] : [];

// The host may wrap the tool result, so visit every text in it.
function* textsIn(value) {
  if (typeof value === 'string') yield value;
  else if (value && typeof value === 'object') for (const item of Object.values(value)) yield* textsIn(item);
}
export function recordReads(env, input) {
  const ids = [...textsIn(input.tool_response)].flatMap(text => {
    // Several entries come as JSON. One entry is Markdown, whose first id line is its own.
    if (text.startsWith('{')) return (JSON.parse(text).entries ?? []).map(entry => entry.entryId);
    return new RegExp('^- id: (' + uuid + ')', 'im').exec(text)?.[1] ?? [];
  });
  if (!ids.length) return;
  const file = readsFile(env, input);
  mkdirSync(dirname(file), { recursive: true });
  appendFileSync(file, ids.join('\n') + '\n');
}

function parseEntry({ entryId, markdown }) {
  const title = /^# (.+)$/m.exec(markdown)?.[1] ?? entryId;
  const field = name => new RegExp('^' + name + ': (.+)$', 'm').exec(markdown)?.[1];
  const start = markdown.indexOf('\n## Content\n');
  const content = start < 0 ? '' : markdown.slice(start + 12).replace(/\n+Raw Provenance: [^\n]*\s*$/, '').trim();
  return { entryId, title, content, activation: { scope: field('scope'), avoidWhen: field('avoidWhen') } };
}

// Returns the folder as the text spells it at the start of a path, for example
// artifacts/active or D:\archive\old.
const spelledFolder = (content, folder) =>
  new RegExp('(?:^|[^\\w./\\\\-]|[a-z]:[\\\\/])(' + folder + ')[\\\\/]', 'im').exec(content)?.[1];

// A rule title such as "every project's artifacts ..." names the folder its text describes.
function rememberFolders(env, input, rules) {
  const folders = {};
  for (const { title, entryId, currentContent } of rules)
    for (const [word] of title.matchAll(/(?<![\w\\/.-])[a-z][\w-]{2,}(?![\w\\/.-])/gi)) {
      // A long rule comes without its text here and is confirmed when something new appears.
      const folder = currentContent ? spelledFolder(currentContent, word) : word;
      if (folder) folders[folder] ??= entryId;
    }
  const file = foldersFile(env, input);
  mkdirSync(dirname(file), { recursive: true });
  writeFileSync(file + '.new', JSON.stringify(folders));
  renameSync(file + '.new', file);
}

// Looks at the disk after a call instead of guessing from the command, so reads never
// match and scripts, variables and parallel calls are covered. Nothing is blocked.
async function checkNewItems(env, request, input) {
  const file = foldersFile(env, input);
  if (!existsSync(file)) return {};
  const folders = JSON.parse(readFileSync(file, 'utf8'));
  // The modification time of the state file is the time of the last check, in whole milliseconds.
  const since = statSync(file).mtimeMs;
  let checked = Date.now();
  const found = [];
  for (let base = resolve(input.cwd); ; base = dirname(base)) {
    for (const folder of Object.keys(folders)) {
      const path = join(base, folder);
      if (!existsSync(path) || !statSync(path).isDirectory()) continue;
      for (const name of readdirSync(path)) {
        const item = statSync(join(path, name), { throwIfNoEntry: false });
        if (!item || Math.floor(item.birthtimeMs) <= since) continue;
        found.push({ folder, name });
        // The file system clock can run slightly ahead of Date.now().
        checked = Math.max(checked, Math.ceil(item.birthtimeMs));
      }
    }
    if (dirname(base) === base) break;
  }
  if (!found.length) return {};
  utimesSync(file, new Date(checked), new Date(checked));
  const notes = [];
  for (const folder of new Set(found.map(item => item.folder))) {
    const names = found.filter(item => item.folder === folder).map(item => item.name);
    const id = folders[folder];
    try {
      if (env.SLOGS_WIKI_HOOK_MODE === 'host' || !env.SLOGS_MCP_TOKEN) throw new LookupError('direct access is off');
      const { title, content } = parseEntry({ entryId: id, markdown: await call(env.SLOGS_MCP_TOKEN, request,
        AbortSignal.timeout(3000), 'llm_wiki_read', { idOrSlug: id }) });
      if (spelledFolder(content, folder) !== folder) continue;
      // The rule itself names this place, literally or as <placeholder>. A Korean particle may follow the name.
      const shown = content.replaceAll('\\', '/').split(folder + '/').slice(1);
      const other = names.filter(name => !shown.some(next => next.startsWith('<') ||
        (next.startsWith(name) && !/^(?:[\w-]|\.\w)/.test(next.slice(name.length)))));
      if (!other.length) continue;
      notes.push('New in ' + folder + ': ' + other.slice(0, 5).join(', ') + (other.length > 5 ? ' and ' + (other.length - 5) + ' more' : '') +
        '. The owner’s Slogs rule about ' + folder + ' does not show this place. If your work made it, move it to where the rule says now, and use that place from here on. ' +
        'Older items there may predate the rule. Keep it only if the user asked for this exact place.\n\n## ' + title + '\n' + content);
    } catch (error) {
      notes.push('New items appeared in ' + folder + '. The owner has a Slogs rule about it (' + id + '), but its text could not be loaded (' +
        reasonOf(error) + '). Read it with llm_wiki_read and check them.');
    }
  }
  if (!notes.length) return {};
  const text = notes.join('\n\n');
  return { hookSpecificOutput: { hookEventName: 'PostToolUse', additionalContext: text.length <= contextLimit ? text
    : text.slice(0, contextLimit - 100) + '\n[Cut here. Read the whole rule with llm_wiki_read.]' } };
}

export async function rulesOutput(event, env = process.env, request = fetch, input) {
  if (event === 'RuleRead') { recordReads(env, input); return {}; }
  if (event === 'NewItems') return checkNewItems(env, request, input);
  if (!['Preferences', 'ReadAgain'].includes(event)) throw new Error('Unsupported Slogs rule event');
  const ids = event === 'ReadAgain' ? readIds(readsFile(env, input)) : [];
  if (event === 'ReadAgain' && !ids.length) return {};
  let additionalContext;
  if (env.SLOGS_WIKI_HOOK_MODE === 'host' || !env.SLOGS_MCP_TOKEN) {
    additionalContext = 'Slogs rule texts were not loaded automatically. Read them with the enabled Slogs MCP connection: ' +
      (ids.length ? 'llm_wiki_read for ' + ids.slice(0, maxReads).join(', ') : 'llm_wiki_session_corrections with categoryPath=preference') + '.';
  } else {
    try {
      const signal = AbortSignal.timeout(7000);
      const found = await preferences(env.SLOGS_MCP_TOKEN, request, signal);
      const common = preferenceContext(found);
      if (event === 'Preferences') {
        if (!found.rules.length) return {};
        additionalContext = common.text;
        try { rememberFolders(env, input, found.rules); }
        catch (error) { additionalContext += '\n\nNew folders are not checked in this session, because the plugin could not save its state (' + reasonOf(error) + ').'; }
      }
      else {
        const all = ids.filter(id => !common.delivered.includes(id)), wanted = all.slice(0, maxReads);
        if (!wanted.length) return {};
        const [idOrSlug, ...additionalEntryIds] = wanted;
        const text = await call(env.SLOGS_MCP_TOKEN, request, signal, 'llm_wiki_read',
          { idOrSlug, ...(additionalEntryIds.length ? { additionalEntryIds } : {}) });
        // One entry comes back as Markdown and several as JSON. Deleted rules are left out.
        const entries = additionalEntryIds.length ? JSON.parse(text).entries : [{ entryId: idOrSlug, markdown: text }];
        additionalContext = compose('Slogs LLM Wiki: current text of rules you read earlier in this session. The summary may have dropped them. They still apply to matching work.',
          [...entries.map(parseEntry), ...all.slice(maxReads).map(entryId => ({ entryId, title: '(read earlier)' }))]).text;
      }
    } catch (error) {
      additionalContext = 'Slogs rule texts could not be loaded (' + reasonOf(error) +
        '). Read the matching rules with llm_wiki_read before working, and tell the user if that fails too.';
    }
  }
  return { hookSpecificOutput: { hookEventName: 'SessionStart', additionalContext } };
}

if (process.argv[1] && existsSync(process.argv[1]) && realpathSync(process.argv[1]) === realpathSync(fileURLToPath(import.meta.url))) {
  let input;
  try { input = JSON.parse(readFileSync(0, 'utf8')); }
  // JSON.parse error messages can include private hook input.
  catch { throw Error('SLOGS_HOOK_INPUT_INVALID'); }
  process.stdout.write(JSON.stringify(await rulesOutput(process.argv[2], process.env, fetch, input)) + '\n');
}
