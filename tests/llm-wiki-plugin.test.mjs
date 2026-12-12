import assert from 'node:assert/strict';
import test from 'node:test';
import { spawnSync } from 'node:child_process';
import { mkdtemp, readFile, rm, symlink } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { hookOutput } from '../plugins/slogs-llm-wiki/hooks/corrections.mjs';

const fixtureEnv = { SLOGS_MCP_TOKEN: 'test-only' };
const rule = { entryId: 'a', version: '2026-11-25T00:00:00Z', categoryPath: 'project/newsletter',
  title: 'Newsletter style', currentContent: 'Use a diamond.', activation: { scope: 'newsletter' } };
const page = { scope: 'owner-private', rules: [rule], pendingCorrections: [], nextAfter: null };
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
      jsonrpc: '2.0', id: 1, method: 'tools/call', params: { name: 'llm_wiki_session_corrections', arguments: {} },
    });
    return Response.json(rpc(page));
  };
  for (const event of ['SessionStart', 'sessionStart']) {
    const output = await hookOutput(event, fixtureEnv, fetch);
    const context = event === 'sessionStart' ? output.additionalContext : output.hookSpecificOutput.additionalContext;
    assert.ok(context.includes(rule.currentContent));
    assert.match(context, /Check the first result against each matching rule and fix mismatches/);
    assert.ok(!context.includes(fixtureEnv.SLOGS_MCP_TOKEN));
  }
  assert.equal(calls, 2);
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

test('long entries, unfinished intake IDs and later pages survive a streamed result', async () => {
  const response = rpc({ ...page, rules: [{ ...rule, currentContent: 'x'.repeat(600), repeatedDecision: true }],
    pendingCorrections: [{ turnId: 'turn-1', candidateId: 'candidate-1', decisionText: 'not necessary for lookup' }], nextAfter: 'next-id' });
  const stream = ': heartbeat\r\n\r\nevent: message\r\ndata: ' + JSON.stringify(response) + '\r\n\r\n';
  const output = await hookOutput('sessionStart', fixtureEnv, async () => new Response(stream, { headers: { 'content-type': 'text/event-stream' } }));
  const data = JSON.parse(output.additionalContext.split('Owner data:\n')[1]);
  assert.equal(data.nextAfter, 'next-id');
  assert.deepEqual(data.pendingCorrections, [{ turnId: 'turn-1', candidateId: 'candidate-1' }]);
  assert.equal(data.rules[0].entryId, rule.entryId);
  assert.equal(data.rules[0].version, rule.version);
  assert.equal(data.rules[0].categoryPath, rule.categoryPath);
  assert.equal(data.rules[0].fullReadRequired, true);
  assert.equal(data.rules[0].repeatedDecision, true);
  assert.match(output.additionalContext, /point of use/);
  assert.ok(!('currentContent' in data.rules[0]));
});

test('startup hooks keep rule metadata and pending IDs when inline bodies exceed the index limit', async () => {
  const rules = Array.from({ length: 12 }, (_, index) => ({ ...rule, entryId: `rule-${index}`,
    currentContent: '본문 '.repeat(145), activation: { useWhen: '조건 '.repeat(55), scope: '현재 작업만' } }));
  const pending = { turnId: 'turn-1', candidateId: 'candidate-1', decisionText: 'recover explicitly' };
  for (const event of ['SessionStart', 'sessionStart']) {
    const output = await hookOutput(event, fixtureEnv, fixture({ ...page, rules,
      pendingCorrections: [pending], nextAfter: 'server-next' }));
    const context = event === 'sessionStart' ? output.additionalContext : output.hookSpecificOutput.additionalContext;
    const index = context.split('Owner data:\n')[1];
    assert.ok(index?.length <= 6500);
    const data = JSON.parse(index);
    assert.deepEqual(data.rules.map(item => item.entryId), rules.map(item => item.entryId));
    assert.equal(data.nextAfter, 'server-next');
    assert.deepEqual(data.pendingCorrections, [{ turnId: pending.turnId, candidateId: pending.candidateId }]);
    assert.ok(data.rules.some(item => item.fullReadRequired && !('currentContent' in item)));
    assert.ok(data.rules.some(item => item.currentContent === rules[0].currentContent));
  }
});

test('oversized metadata continues after the last delivered rule and never jumps over an omitted rule', async () => {
  const rules = Array.from({ length: 12 }, (_, index) => ({ ...rule, entryId: `rule-${index}`,
    activation: { useWhen: '조건 '.repeat(140), scope: '범위 '.repeat(50) } }));
  const revision = 'a'.repeat(64);
  const output = await hookOutput('sessionStart', fixtureEnv, fixture({ ...page, rules, revision, nextAfter: null,
    pendingCorrections: [{ turnId: 'turn-1', candidateId: 'candidate-1' }] }));
  const index = output.additionalContext.split('Owner data:\n')[1];
  assert.ok(index?.length <= 6500);
  const data = JSON.parse(index);
  assert.ok(data.rules.length > 0 && data.rules.length < rules.length);
  assert.equal(data.revision, revision);
  assert.match(output.additionalContext, /knownRevision with after/);
  assert.deepEqual(data.rules.map(item => item.entryId), rules.slice(0, data.rules.length).map(item => item.entryId));
  assert.equal(data.nextAfter, rules[data.rules.length - 1].entryId);
  assert.equal(rules[rules.findIndex(item => item.entryId === data.nextAfter) + 1].entryId, `rule-${data.rules.length}`);
  assert.deepEqual(data.pendingCorrections, [{ turnId: 'turn-1', candidateId: 'candidate-1' }]);
});

test('a single oversized rule keeps pending IDs and requests the first page', async () => {
  const output = await hookOutput('sessionStart', fixtureEnv, fixture({ ...page,
    rules: [{ ...rule, activation: { scope: '범위 '.repeat(2400) } }], nextAfter: 'server-next',
    pendingCorrections: [{ turnId: 'turn-1', candidateId: 'candidate-1' }] }));
  assert.match(output.additionalContext, /read the first page/);
  const data = JSON.parse(output.additionalContext.split('Owner data:\n')[1]);
  assert.deepEqual(data, { rules: [], nextAfter: null,
    pendingCorrections: [{ turnId: 'turn-1', candidateId: 'candidate-1' }] });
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
