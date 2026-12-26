import assert from 'node:assert/strict';
import test, { after } from 'node:test';
import { spawn, spawnSync } from 'node:child_process';
import { mkdir, mkdtemp, readdir, readFile, rm, symlink } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { setTimeout as delay } from 'node:timers/promises';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { applyIndexChanges, hookOutput } from '../plugins/slogs-llm-wiki/hooks/corrections.mjs';
import { rulesOutput } from '../plugins/slogs-llm-wiki/hooks/rules.mjs';

const fixtureEnv = { SLOGS_MCP_TOKEN: 'test-only' };
const rule = { entryId: 'a', version: '2026-11-25T00:00:00Z', categoryPath: 'project/newsletter',
  title: 'Newsletter style', currentContent: 'Use a diamond.', activation: { scope: 'newsletter' } };
const page = { scope: 'owner-private', rules: [rule], total: 1, pendingCorrections: [], nextAfter: null };
const ownerData = output => JSON.parse((output.additionalContext ?? output.hookSpecificOutput.additionalContext).split('Owner data:\n')[1]);
const rpc = value => ({ jsonrpc: '2.0', id: 1, result: { content: [{ type: 'text', text: JSON.stringify(value) }] } });
const fixture = value => async () => Response.json(rpc(value));

test('both native commands run through a plugin directory link', async () => {
  const work = await mkdtemp(join(tmpdir(), 'slogs-hook-entry-'));
  try {
    const hooks = fileURLToPath(new URL('../plugins/slogs-llm-wiki/hooks/', import.meta.url));
    const link = join(work, 'plugin-hooks');
    await symlink(hooks, link, process.platform === 'win32' ? 'junction' : 'dir');

    const env = { ...process.env, SLOGS_WIKI_HOOK_MODE: 'host' };
    delete env.SLOGS_MCP_TOKEN;
    for (const root of [hooks, link]) {
      const entry = join(root, 'corrections.mjs');
      const start = spawnSync(process.execPath, [entry, 'SessionStart'], { env, encoding: 'utf8' });
      assert.equal(start.status, 0, start.stderr);
      const startOutput = JSON.parse(start.stdout).hookSpecificOutput;
      assert.equal(startOutput.hookEventName, 'SessionStart');
      assert.match(startOutput.additionalContext, /enabled Slogs MCP connection/);
      const submit = spawnSync(process.execPath, [entry, 'UserPromptSubmit'], { env, encoding: 'utf8' });
      assert.equal(submit.status, 0, submit.stderr);
      assert.equal(JSON.parse(submit.stdout).hookSpecificOutput.hookEventName, 'UserPromptSubmit');
    }
  } finally {
    await rm(work, { recursive: true });
  }
});

test('the three hosts install the same plugin and use token references', async () => {
  const root = new URL('../plugins/slogs-llm-wiki/', import.meta.url);
  const manifest = async path => JSON.parse(await readFile(new URL(path, root), 'utf8'));
  const configs = await Promise.all(['.codex-plugin', '.github/plugin', '.claude-plugin']
    .map(path => manifest(path + '/plugin.json')));
  for (const config of configs) {
    assert.equal(config.name, 'slogs-llm-wiki');
    assert.equal(config.version, configs[0].version);
    assert.equal(config.mcpServers.slogs.url, 'https://slogs.dev/mcp');
    assert.ok((await manifest(config.hooks)).hooks);
  }
  assert.equal(configs[0].mcpServers.slogs.bearer_token_env_var, 'SLOGS_MCP_TOKEN');
  const copilot = (await manifest(configs[1].hooks)).hooks.userPromptTransformed[0];
  for (const command of [copilot.bash, copilot.powershell]) assert.match(command, / userPromptTransformed$/);
  for (const config of [configs[0], configs[2]]) {
    const definition = await manifest(config.hooks);
    const label = definition.hooks.SessionStart[0].hooks[0].statusMessage;
    assert.match(label, /답변 전에.*Slogs.*교정 기준.*읽기/);
    assert.match(definition.hooks.UserPromptSubmit[0].hooks[0].command, / UserPromptSubmit$/);
  }
  for (const config of configs.slice(1)) assert.equal(config.mcpServers.slogs.headers.Authorization, 'Bearer ${SLOGS_MCP_TOKEN}');
});

test('every automatic read has a fixed origin, fixed arguments and no transcript or user text', async () => {
  let calls = 0;
  const fetch = async (url, options) => {
    calls++;
    assert.equal(url, 'https://slogs.dev/mcp');
    assert.equal(options.redirect, 'error');
    assert.deepEqual(JSON.parse(options.body), {
      jsonrpc: '2.0', id: 1, method: 'tools/call', params: { name: 'llm_wiki_session_corrections', arguments: { indexOnly: true } },
    });
    return Response.json(rpc(page));
  };
  for (const event of ['SessionStart', 'sessionStart']) {
    const output = await hookOutput(event, fixtureEnv, fetch);
    const context = event === 'sessionStart' ? output.additionalContext : output.hookSpecificOutput.additionalContext;
    assert.ok(context.includes(rule.entryId) && context.includes(rule.title));
    assert.match(context, /Read each matching rule with llm_wiki_read/);
    assert.match(context, /Check the first result against each matching rule and fix mismatches/);
    assert.ok(!context.includes(fixtureEnv.SLOGS_MCP_TOKEN));
  }
  assert.equal(calls, 2);
});

test('startup scopes only the same native conversation and never forwards raw host input', async () => {
  const native = 'f69c7c5c-e606-4bd4-9657-a11db39574bf';
  const ids = [];
  const lookup = async (_, options) => {
    assert.doesNotMatch(options.body, /private-chat|private-path/);
    assert.ok(!options.body.includes(native));
    const args = JSON.parse(options.body).params.arguments;
    ids.push(args.conversationId);
    return Response.json(rpc(page));
  };
  for (const input of [{ session_id: native }, { sessionId: native.toUpperCase() },
    { session_id: native.replace('f69c', '029e') }, { session_id: 'private-chat' }]) {
    const response = await hookOutput('SessionStart', fixtureEnv, lookup,
      { ...input, prompt: 'private-chat', cwd: 'private-path' });
    const context = response.hookSpecificOutput.additionalContext;
    assert.doesNotMatch(context, /private-chat|private-path/);
    assert.ok(!context.includes(native));
    if (ids.at(-1)) assert.ok(context.includes('conversationId=' + ids.at(-1)));
    assert.match(context, /changesOnly/);
  }
  assert.match(ids[0], /^[a-f0-9-]{36}$/);
  assert.equal(ids[0], ids[1]);
  assert.notEqual(ids[0], ids[2]);
  assert.equal(ids[3], undefined);
  // An inherited variable must not merge this session with another one.
  await hookOutput('SessionStart', { ...fixtureEnv, CODEX_THREAD_ID: native.replace('f69c', '029e') }, lookup, { session_id: native });
  assert.equal(ids.at(-1), ids[0]);
  const local = await hookOutput('SessionStart', { SLOGS_WIKI_HOOK_MODE: 'host', CODEX_THREAD_ID: native },
    () => assert.fail('host mode must stay offline'));
  assert.ok(local.hookSpecificOutput.additionalContext.includes('conversationId=' + ids[0]));
});

test('the hook waits for late and large host input', async () => {
  const hook = fileURLToPath(new URL('../plugins/slogs-llm-wiki/hooks/corrections.mjs', import.meta.url));
  const native = 'f69c7c5c-e606-4bd4-9657-a11db39574bf';
  await Promise.all([['SessionStart', 300, 1], ['sessionStart', 300, 1], ['userPromptTransformed', 300, 1],
    ['userPromptTransformed', 0, 2_000_000]].map(async ([event, delay, length]) => {
    const child = spawn(process.execPath, [hook, event], { env: { ...process.env, SLOGS_WIKI_HOOK_MODE: 'host' } });
    let output = '', errors = '';
    child.stdout.setEncoding('utf8').on('data', text => output += text);
    child.stderr.setEncoding('utf8').on('data', text => errors += text);
    // A failed hook closes the pipe early. Report its own error instead of EPIPE.
    child.stdin.on('error', () => {});
    const closed = new Promise(resolve => child.on('close', resolve));
    setTimeout(() => child.stdin.end(JSON.stringify({ session_id: native, transformedPrompt: 'x'.repeat(length) })), delay);
    assert.equal(await closed, 0, event + ': ' + errors);
    assert.match(output, /conversationId=[a-f0-9-]{36}/);
  }));
});

test('a complete retained index consumes changes locally, preserves order and refreshes pending work', () => {
  const first = { ...page, categoryPath: null, total: 3, revision: 'a'.repeat(64),
    rules: ['a', 'b', 'c'].map(entryId => ({ ...rule, entryId })) };
  const delta = { ...page, categoryPath: null, baseRevision: first.revision, revision: 'b'.repeat(64),
    unchanged: false, total: 3, positions: [0, 2], removedEntryIds: ['b'], rules: [
      { ...rule, entryId: 'c', repeatedDecision: true }, { ...rule, entryId: 'd' }] };
  const expected = applyIndexChanges(first, delta);
  assert.deepEqual(expected.rules.map(x => x.entryId), ['c', 'a', 'd']);
  assert.ok(expected.rules[0].repeatedDecision);
  assert.equal(first.rules[0].entryId, 'a');
  const result = spawnSync(process.execPath, [fileURLToPath(new URL('../plugins/slogs-llm-wiki/hooks/corrections.mjs', import.meta.url)),
    'ApplyIndexChanges'], { input: JSON.stringify({ index: first, delta }), encoding: 'utf8' });
  assert.equal(result.status, 0, result.stderr);
  assert.deepEqual(JSON.parse(result.stdout), expected);
  const invalid = spawnSync(process.execPath, [fileURLToPath(new URL('../plugins/slogs-llm-wiki/hooks/corrections.mjs', import.meta.url)),
    'ApplyIndexChanges'], { input: 'invalid-private-content', encoding: 'utf8' });
  assert.notEqual(invalid.status, 0);
  assert.match(invalid.stderr, /SLOGS_HOOK_INPUT_INVALID/);
  assert.doesNotMatch(invalid.stderr, /invalid-private-content/);
  const refreshed = applyIndexChanges(expected, { ...delta, baseRevision: expected.revision, unchanged: true,
    rules: [], removedEntryIds: [], positions: [], pendingCorrections: [{ turnId: 'open' }] });
  assert.deepEqual(refreshed.pendingCorrections, [{ turnId: 'open' }]);
  for (const bad of [{ total: 0 }, { positions: [0, 0] }, { baseRevision: 'other' }, { nextAfter: 'more' },
    { categoryPath: 'different' }, { removedEntryIds: ['unknown'] }, { rules: [rule, rule] }, { unchanged: true }])
    assert.throws(() => applyIndexChanges(first, { ...delta, ...bad }), /SESSION_DELTA/);
  assert.throws(() => applyIndexChanges({ ...first, nextAfter: 'more' }, delta), /BASE_MISMATCH/);
});

test('consecutive prompt hooks request a contextual feedback check without fetching or retaining the prompt', async () => {
  for (const text of ['앞으로 같은 유형에 적용해 주세요.', '방금 수정한 방향이 좋습니다.', '이번만 바꿔 주세요.']) {
    const env = { ...fixtureEnv, SLOGS_TEST_PROMPT: text };
    const response = await hookOutput('UserPromptSubmit', env, () => assert.fail('Per-turn hook fetched private data'));
    const { additionalContext, hookEventName } = response.hookSpecificOutput;
    assert.equal(hookEventName, 'UserPromptSubmit');
    assert.match(additionalContext, /limits a change to this result.+skip llm_wiki_capture for it.+privately save and verify/s);
    assert.match(additionalContext, /standing rule, important decision, or reusable correction/);
    assert.match(additionalContext, /praise or criticism against the preceding result/);
    assert.match(additionalContext, /correctionDecision and correctionCategoryPath/);
    assert.match(additionalContext, /vague reactions, secrets, and unauthorized content/);
    assert.ok(additionalContext.length < 645);
    assert.ok(!additionalContext.includes(text));
  }
});

test('Copilot follow-ups keep the prompt local and respect cancellation', async () => {
  const noFetch = () => assert.fail('Copilot prompt transformation fetched private data');
  const transform = transformedPrompt => hookOutput('userPromptTransformed', fixtureEnv, noFetch, { transformedPrompt });
  assert.deepEqual(await transform(' '), {});
  const { modifiedTransformedPrompt } = await transform('Follow up');
  assert.ok(modifiedTransformedPrompt.startsWith('Follow up\n\n'));
  assert.match(modifiedTransformedPrompt, /llm_wiki_read.*On cancellation, acknowledge and stop/);
});

// Serves an index in server order and fails when a request carries anything local.
const serve = (all, extra = {}, failAt = Infinity) => {
  const requests = [];
  const request = async (_, options) => {
    const args = JSON.parse(options.body).params.arguments;
    requests.push(args);
    if (requests.length > failAt) throw new Error('private diagnostic');
    const start = args.after ? all.findIndex(item => item.entryId === args.after) + 1 : 0;
    const rules = all.slice(start, start + 48);
    return Response.json(rpc({ ...page, rules, total: all.length, revision: 'r'.repeat(64), ...(start ? {} : extra),
      nextAfter: start + 48 < all.length ? rules.at(-1).entryId : null }));
  };
  return { request, requests };
};
const many = (count, categoryPath, prefix) => Array.from({ length: count }, (_, i) => ({ ...rule,
  entryId: prefix + String(i).padStart(4, '0') + '-0000-4000-8000-000000000000', categoryPath,
  title: '다시 적용할 한국어 기준 제목 ' + i, activation: { useWhen: '한국어로 적은 적용 조건을 확인할 때 '.repeat(3), scope: '범위' } }));

test('startup reads every page and puts rules for the working folder before newer unrelated rules', async () => {
  const all = [...many(60, 'another/project', 'aaaa'), ...many(6, 'garden-app/style', 'bbbb'), ...many(5, 'preference/language', 'cccc')];
  const { request, requests } = serve(all);
  const output = await hookOutput('SessionStart', fixtureEnv, request, { cwd: 'D:\\private-path\\Garden App' });
  const data = ownerData(output);
  assert.deepEqual(requests, [{ indexOnly: true }, { indexOnly: true, after: all[47].entryId, knownRevision: 'r'.repeat(64) }]);
  assert.ok(data.complete && data.matchedProject);
  assert.equal(data.total, all.length);
  assert.equal(data.delivered.project, '6/6');
  assert.deepEqual(data.project.map(item => item.entryId), all.slice(60, 66).map(item => item.entryId));
  assert.equal(data.preferences.length, 5);
  assert.ok(data.recent.length > 0 && data.recent[0].entryId === all[0].entryId);
  assert.ok(!('nextAfter' in data));
  assert.doesNotMatch(JSON.stringify(output), /private-path|Garden App/);

  for (const [cwd, matched] of [['/home/me/garden-app/src', 6], ['/home/me/src', 0], ['/home/me/다시적용할', 71], [undefined, 0]]) {
    const other = ownerData(await hookOutput('SessionStart', fixtureEnv, serve(all).request, { cwd }));
    assert.equal(Number(other.delivered.project.split('/')[1]), matched, cwd);
    assert.equal(other.matchedProject, matched > 0);
    assert.ok(other.project.length + other.recent.length > 0);
  }
});

test('a subfolder or worktree gets the rules of its project, not of a same-named topic elsewhere', async () => {
  const all = [...many(2, 'other/docs', 'aaaa'), ...many(2, 'project/orchard/style', 'bbbb'), ...many(2, 'garden/voxel', 'cccc')];
  for (const [cwd, prefix] of [['W:\\Work\\Garden\\docs', 'cccc'], ['/work/garden/.claude/worktrees/brave-fox', 'cccc'],
    ['/work/Orchard', 'bbbb'], ['/work/orchard/.claude/worktrees/brave-fox', 'bbbb'], ['/work/orchard/docs', 'bbbb']]) {
    const data = ownerData(await hookOutput('SessionStart', fixtureEnv, serve(all).request, { cwd }));
    assert.deepEqual(data.project.map(item => item.entryId.slice(0, 4)), [prefix, prefix], cwd);
  }
});

test('the whole startup context stays below the byte limit that made Codex cut it', async () => {
  const pendingCorrections = Array.from({ length: 12 }, (_, i) => ({ turnId: 'f69c7c5c-e606-4bd4-9657-a11db39574' + (10 + i),
    candidateId: String(i).padStart(64, 'c'), decisionText: '조회에 필요 없는 본문' }));
  const session = { session_id: 'f69c7c5c-e606-4bd4-9657-a11db39574bf', cwd: '/work/garden' };
  for (const extra of [{}, { pendingCorrections, abandonedCorrections: pendingCorrections }])
    for (const event of ['SessionStart', 'sessionStart']) {
      const all = [...many(100, 'garden/voxel', 'aaaa'), ...many(40, 'preferences/style', 'bbbb')];
      const output = await hookOutput(event, fixtureEnv, serve(all, extra).request, session);
      const context = output.additionalContext ?? output.hookSpecificOutput.additionalContext;
      assert.ok(Buffer.byteLength(context) <= 9500, String(Buffer.byteLength(context)));
      const data = ownerData(output);
      assert.ok(data.project.length > 0 && data.preferences.length > 0);
      assert.equal(data.delivered.project, data.project.length + '/100');
      assert.equal(data.pendingCorrections.length, extra.pendingCorrections ? 12 : 0);
      if (extra.pendingCorrections) {
        assert.deepEqual(data.pendingCorrections[0], { turnId: pendingCorrections[0].turnId, candidateId: pendingCorrections[0].candidateId });
        assert.equal(data.abandonedCorrections.length, 12);
        assert.match(context, /without conversationId/);
        assert.ok(!context.includes('조회에 필요 없는 본문'));
      }
    }
});

test('a scan that stops midway is reported as incomplete and keeps unfinished work', async () => {
  const pendingCorrections = [{ turnId: 'turn-1', candidateId: 'candidate-1' }];
  const output = await hookOutput('sessionStart', fixtureEnv, serve(many(60, 'garden', 'aaaa'), { pendingCorrections }, 1).request);
  const data = ownerData(output);
  assert.equal(data.complete, false);
  assert.match(output.additionalContext, /lookup is incomplete/);
  assert.doesNotMatch(output.additionalContext, /lookup succeeded|private diagnostic/);
  assert.deepEqual(data.pendingCorrections, pendingCorrections);
  let calls = 0;
  const looping = async () => { calls++; return Response.json(rpc({ ...page, nextAfter: 'a' })); };
  assert.equal(ownerData(await hookOutput('sessionStart', fixtureEnv, looping)).complete, false);
  assert.equal(calls, 2);
});

test('streamed pages and repeated decisions survive selection', async () => {
  const stream = ': heartbeat\r\n\r\nevent: message\r\ndata: ' + JSON.stringify(rpc({ ...page, rules: [{ ...rule, repeatedDecision: true }] })) + '\r\n\r\n';
  const output = await hookOutput('sessionStart', fixtureEnv, async () => new Response(stream, { headers: { 'content-type': 'text/event-stream' } }));
  assert.equal(ownerData(output).recent[0].repeatedDecision, true);
  assert.match(output.additionalContext, /point of use/);
});

test('missing credentials and host-managed mode never open the network', async () => {
  let calls = 0;
  for (const env of [{}, { ...fixtureEnv, SLOGS_WIKI_HOOK_MODE: 'host' }]) {
    const result = await hookOutput('sessionStart', env, () => { calls++; });
    assert.doesNotMatch(result.additionalContext, /lookup succeeded/);
  }
  assert.equal(calls, 0);
});

test('unauthorized, malformed, wrong-owner and transport errors never become an empty success', async () => {
  for (const request of [
    async () => new Response('private diagnostic', { status: 401 }),
    async () => new Response('private diagnostic'),
    fixture({ ...page, scope: 'public' }),
    async () => { throw new Error('private diagnostic'); },
  ]) {
    const output = await hookOutput('sessionStart', fixtureEnv, request);
    assert.doesNotMatch(output.additionalContext, /lookup succeeded|private diagnostic/);
    assert.match(output.additionalContext, /failed|did not complete/);
  }
});

// Claude rule texts: the startup list alone was not enough, so bodies are delivered too.
const ruleData = await mkdtemp(join(tmpdir(), 'slogs-rule-data-'));
after(() => rm(ruleData, { recursive: true }));
const ruleEnv = { ...fixtureEnv, CLAUDE_PLUGIN_DATA: ruleData };
const ruleId = i => String(i).padStart(8, '0') + '-0000-4000-8000-000000000000';
const texts = output => output.hookSpecificOutput?.additionalContext;
const bodies = (count, size) => Array.from({ length: count }, (_, i) => ({ ...rule, entryId: ruleId(i), categoryPath: 'preference/topic',
  title: '공통 기준 ' + i, currentContent: '본문' + i + ' ' + '가'.repeat(size), activation: { useWhen: '때', avoidWhen: '예외 ' + i, scope: '전역' } }));
const markdown = (id, content) => '# 제목 ' + id.slice(0, 8) + '\n\n- id: ' + id + '\n\n## Source Prompt\n\nscope: 전역\navoidWhen: 없음\n\n## Content\n\n' +
  content + '\n\nRaw Provenance: 1 stored records omitted.\n';
// Serves both tools, 12 rules per page like the server, and records every request body.
const ruleServer = (all, sent = [], stored = {}) => async (url, options) => {
  assert.equal(url, 'https://slogs.dev/mcp');
  assert.equal(options.redirect, 'error');
  const { name, arguments: args } = JSON.parse(options.body).params;
  sent.push({ name, args });
  if (name === 'llm_wiki_read') {
    const ids = [args.idOrSlug, ...(args.additionalEntryIds ?? [])];
    const text = ids.length === 1 ? markdown(ids[0], stored[ids[0]]) : JSON.stringify({ missingEntryIds: ids.filter(id => !stored[id]),
      entries: ids.filter(id => stored[id]).map(entryId => ({ entryId, markdown: markdown(entryId, stored[entryId]) })) });
    return Response.json({ jsonrpc: '2.0', id: 1, result: { content: [{ type: 'text', text }] } });
  }
  const start = args.after ? all.findIndex(item => item.entryId === args.after) + 1 : 0;
  const rules = all.slice(start, start + 12);
  return Response.json(rpc({ ...page, revision: 'r'.repeat(64), rules, nextAfter: start + 12 < all.length ? rules.at(-1).entryId : null }));
};

test('Claude receives whole rule bodies below its character limit and learns how many are missing', async () => {
  for (const [count, size] of [[3, 100], [44, 300], [30, 1900], [200, 5]]) {
    const all = bodies(count, size), sent = [];
    const text = texts(await rulesOutput('Preferences', ruleEnv, ruleServer(all, sent), { session_id: 'private-chat', cwd: 'private-path' }));
    assert.ok(text.length <= 9800, String(text.length));
    const whole = all.filter(item => text.includes(item.currentContent + '\n') || text.endsWith(item.currentContent));
    assert.ok(whole.length > 0 && whole[0] === all[0]);
    assert.equal(text.split('본문').length - 1, whole.length, 'a body was cut');
    assert.match(text, /except: 예외 0/);
    if (whole.length < count) assert.ok(text.includes('Not included here: ' + (count > 60 ? 'at least ' + (61 - whole.length) : count - whole.length) + ' more'));
    else assert.doesNotMatch(text, /Not included/);
    assert.deepEqual(sent[0], { name: 'llm_wiki_session_corrections', args: { categoryPath: 'preference' } });
    assert.equal(sent.length, Math.min(Math.ceil(count / 12), 5));
    assert.doesNotMatch(JSON.stringify(sent), /private/);
  }
  const long = [{ ...bodies(1, 1)[0], currentContent: undefined, fullReadRequired: true }];
  assert.ok(texts(await rulesOutput('Preferences', ruleEnv, ruleServer(long), { session_id: 's' })).includes('- ' + ruleId(0) + ' 공통 기준 0'));
});

test('rules read in a session return after compaction, newest first, without repeating the common ones', async () => {
  const data = await mkdtemp(join(tmpdir(), 'slogs-rule-reads-'));
  try {
    const env = { ...fixtureEnv, CLAUDE_PLUGIN_DATA: data };
    const session = { session_id: 'f69c7c5c-e606-4bd4-9657-a11db39574bf' };
    const common = bodies(2, 10), sent = [];
    const stored = Object.fromEntries(Array.from({ length: 12 }, (_, i) => [ruleId(100 + i), '프로젝트 본문 ' + i + '.']));
    const server = ruleServer(common, sent, stored);
    const read = (ids, input = session) => rulesOutput('RuleRead', env, () => assert.fail('recording must stay local'),
      { ...input, tool_input: { idOrSlug: 'private-slug' }, tool_response: ids.map(id => ({ type: 'text', text: markdown(id, 'private-body') })) });
    assert.deepEqual(await rulesOutput('ReadAgain', env, server, session), {});
    assert.equal(sent.length, 0);

    await read([ruleId(100)]);
    assert.match(texts(await rulesOutput('ReadAgain', env, server, session)), /프로젝트 본문 0\.$/);
    await read([ruleId(0), ...Object.keys(stored).slice(1)]);
    await read([ruleId(100)]);
    sent.length = 0;
    const text = texts(await rulesOutput('ReadAgain', env, server, session));
    const order = [...text.matchAll(/프로젝트 본문 (\d+)\./g)].map(match => Number(match[1]));
    assert.deepEqual(order, [0, 11, 10, 9, 8, 7, 6, 5]);
    assert.match(text, /Not included here: 4 more stored rules/);
    assert.ok(text.includes(ruleId(101)));
    assert.ok(!text.includes('공통 기준'));
    assert.doesNotMatch(text, /Raw Provenance|private/);
    assert.doesNotMatch(JSON.stringify(sent), /private|f69c7c5c/);

    // Several entries arrive as JSON, and an ID quoted inside a rule was not read.
    const quoted = { ...session, agent_id: 'quoted' };
    const batch = JSON.stringify({ entries: [{ entryId: ruleId(103), markdown: markdown(ruleId(103), '- id: ' + ruleId(104)) }] });
    await rulesOutput('RuleRead', env, server, { ...quoted, tool_response: { content: [{ type: 'text', text: batch }] } });
    await rulesOutput('RuleRead', env, server, { ...quoted, tool_response: markdown(ruleId(105), '- id: ' + ruleId(104)) });
    const again = texts(await rulesOutput('ReadAgain', env, server, quoted));
    assert.match(again, /본문 5\.[^]*본문 3\./);
    assert.doesNotMatch(again, /본문 4\./);

    // A helper and another session keep their own reads.
    for (const other of [{ ...session, agent_id: 'a1' }, { session_id: 'other' }])
      assert.deepEqual(await rulesOutput('ReadAgain', env, server, other), {});
    const files = await readdir(join(data, 'rule-reads'));
    assert.equal(files.length, 2);
    assert.match(await readFile(join(data, 'rule-reads', files[0]), 'utf8'), /^(?:[a-f0-9-]{36}\n)+$/);
  } finally {
    await rm(data, { recursive: true });
  }
});

test('missing rule texts are reported with their cause and never quote private errors', async () => {
  for (const [request, cause] of [
    [async () => new Response('private diagnostic', { status: 401 }), /HTTP 401/],
    [async () => new Response('private diagnostic'), /could not be loaded \(SyntaxError\)/],
    [fixture({ ...page, scope: 'public' }), /Invalid rule page/],
    [async () => { throw new DOMException('private diagnostic', 'TimeoutError'); }, /TimeoutError/],
  ]) {
    const text = texts(await rulesOutput('Preferences', ruleEnv, request, { session_id: 's' }));
    assert.match(text, cause);
    assert.match(text, /llm_wiki_read/);
    assert.doesNotMatch(text, /private/);
  }
  for (const env of [{}, { ...fixtureEnv, SLOGS_WIKI_HOOK_MODE: 'host' }])
    assert.match(texts(await rulesOutput('Preferences', env, () => assert.fail('must stay offline'))), /not loaded automatically.+categoryPath=preference/);
});

test('a lookup that stops midway or cannot save its state still delivers what it read', async () => {
  const all = bodies(20, 10);
  let calls = 0;
  const failing = async (...args) => calls++ ? new Response('private diagnostic', { status: 500 }) : ruleServer(all)(...args);
  const partial = texts(await rulesOutput('Preferences', ruleEnv, failing, { session_id: 's' }));
  assert.ok(partial.includes(all[11].currentContent));
  assert.match(partial, /at least 1 more stored rules \(the lookup stopped: HTTP 500\)/);
  const unsaved = texts(await rulesOutput('Preferences', fixtureEnv, ruleServer(all), { session_id: 's' }));
  assert.ok(unsaved.includes(all[0].currentContent));
  assert.match(unsaved, /New folders are not checked in this session/);
  assert.deepEqual(await rulesOutput('Preferences', ruleEnv, ruleServer([]), { session_id: 'none' }), {});
});

test('something new in a folder that a rule governs is reported right after the call that made it', async () => {
  const cwd = await mkdtemp(join(tmpdir(), 'slogs new items-'));
  try {
    await mkdir(join(cwd, 'artifacts/old-run'), { recursive: true });
    await mkdir(join(cwd, 'src/components'), { recursive: true });
    const id = ruleId(7), long = ruleId(9), sent = [];
    const item = bodies(1, 5)[0];
    const all = [{ ...item, entryId: id, title: 'Artifacts and artifacts: 두 폴더로 나눈다', currentContent: 'artifacts/active' },
      { ...item, entryId: ruleId(8), title: 'Name components in PascalCase', currentContent: 'See src/components/Button.' },
      { ...item, entryId: long, title: '긴 기준 reports', currentContent: undefined, fullReadRequired: true }];
    const server = ruleServer(all, sent, { [id]: '결과는 artifacts/active/<작업>에서 만들고 artifacts\\complete로 옮긴다.',
      [long]: 'reports/<이름>에 둔다. ' + 'ㄱ'.repeat(3000) });
    const session = { session_id: 'items', cwd };
    const check = async (extra = {}, request = server, env = ruleEnv) =>
      (await rulesOutput('NewItems', env, request, { ...session, tool_input: { command: 'private-command' }, ...extra })).hookSpecificOutput;
    const make = async (...names) => { await delay(30); for (const name of names) await mkdir(join(cwd, name), { recursive: true }); };
    const offline = () => assert.fail('this call must not reach the network');
    await make('artifacts/before-start');
    assert.equal(await check({}, offline), undefined);
    await delay(30);
    await rulesOutput('Preferences', ruleEnv, server, session);

    // Existing items, unrelated folders and changes inside old folders need no lookup.
    await make('artifacts/old-run/more', 'src/components/new', 'out/artifacts-copy');
    assert.equal(await check({}, offline), undefined);
    await make('artifacts/active/job/one', 'artifacts/complete/job', 'reports/today');
    assert.equal(await check(), undefined);

    sent.length = 0;
    await make('artifacts/run-1', 'artifacts/run-2');
    const report = await check({ cwd: join(cwd, 'src') });
    assert.equal(report.hookEventName, 'PostToolUse');
    assert.match(report.additionalContext, /New in artifacts: run-1, run-2\. .*move it[^]*artifacts\/active\/<작업>에서/i);
    assert.deepEqual(sent, [{ name: 'llm_wiki_read', args: { idOrSlug: id } }]);
    assert.equal(await check({}, offline), undefined);
    await make('artifacts/run-3');
    assert.match((await check({ agent_id: 'a1' })).additionalContext, /: run-3\./);

    await make('artifacts/run-4');
    const failed = await check({}, async () => new Response('private diagnostic', { status: 500 }));
    assert.match(failed.additionalContext, /HTTP 500.+llm_wiki_read/);
    assert.doesNotMatch(failed.additionalContext, /private/);
    for (const env of [{ ...ruleEnv, SLOGS_WIKI_HOOK_MODE: 'host' }, { CLAUDE_PLUGIN_DATA: ruleData }]) {
      await make('artifacts/run-' + Math.random());
      assert.match((await check({}, offline, env)).additionalContext, /direct access is off/);
    }
    await make('artifacts/run-5');
    const cut = await check({}, ruleServer(all, [], { [id]: 'artifacts/active ' + 'ㄴ'.repeat(12000) }));
    assert.ok(cut.additionalContext.length <= 9800 && cut.additionalContext.endsWith('llm_wiki_read.]'));
    for (const name of await readdir(join(ruleData, 'rule-folders')))
      assert.doesNotMatch(await readFile(join(ruleData, 'rule-folders', name), 'utf8'), /private|run-|나눈다|items/);
  } finally {
    await rm(cwd, { recursive: true });
  }
});

test('only Claude registers the rule text hooks, each at its own moment', async () => {
  const hooks = async host => readFile(new URL('../plugins/slogs-llm-wiki/hooks/' + host + '.json', import.meta.url), 'utf8');
  for (const host of ['codex', 'copilot']) assert.doesNotMatch(await hooks(host), /rules\.mjs/);
  const { hooks: claude } = JSON.parse(await hooks('claude'));
  const used = Object.entries(claude).flatMap(([event, groups]) => groups.flatMap(({ matcher, hooks: list }) => list
    .filter(({ command }) => command.includes('rules.mjs')).map(({ command }) => [event, matcher ?? '', command.split(' ').at(-1)])));
  assert.deepEqual(used, [['SessionStart', '', 'Preferences'], ['SessionStart', 'compact', 'ReadAgain'],
    ['PostToolUse', 'mcp__.*__llm_wiki_read$', 'RuleRead'], ['PostToolUse', 'Bash|PowerShell|Write', 'NewItems']]);
});
