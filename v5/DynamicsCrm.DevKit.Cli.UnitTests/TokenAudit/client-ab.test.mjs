import assert from 'node:assert/strict';
import test from 'node:test';
import { createHash } from 'node:crypto';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { summarize, turnUsage, verifyBuild } from './client-ab.mjs';

const usage = { input_tokens: 15149, cached_input_tokens: 14976, output_tokens: 5 };
const end = { type: 'turn.completed', usage };
const read = { tool: 'read_instruction', arguments: { name: 'schema_tools_guide', section: 'column' } };
const call = { type: 'item.completed', item: { type: 'mcp_tool_call', server: 'devkit', status: 'completed', ...read } };

test('idle control has no MCP traffic and retains cache as a subset of input', () => {
    const result = summarize([end], []);
    assert.deepEqual(result.turn, usage);
    assert.equal(result.repeats, 0);
});

test('resume subtracts the previous thread counters exactly once', () => {
    const cumulative = { input_tokens: 30325, cached_input_tokens: 30122, output_tokens: 10 };
    const result = summarize([{ ...end, usage: cumulative }], [], usage);
    assert.deepEqual(result.turn, { input_tokens: 15176, cached_input_tokens: 15146, output_tokens: 5 });
    assert.deepEqual(result.usage, cumulative);
});

test('reject missing, decreasing or inconsistent usage', () => {
    assert.throws(() => summarize([{ type: 'turn.failed' }], []), /Missing/);
    assert.throws(() => turnUsage({ ...usage, cached_input_tokens: null }), /Invalid/);
    assert.throws(() => turnUsage(usage, { ...usage, input_tokens: 20000 }), /Invalid/);
    assert.throws(() => turnUsage({ ...usage, cached_input_tokens: 16000 }), /Invalid/);
});

test('detect duplicate calls even with different argument order and retain fixture errors', () => {
    const retry = { ...read, arguments: { section: 'column', name: 'schema_tools_guide' }, failed: true };
    const answer = { type: 'item.completed', item: { type: 'agent_message', text: 'done' } };
    const result = summarize([call, call, answer, end], [read, retry]);
    assert.equal(result.repeats, 1);
    assert.equal(result.calls[1].failed, true);
    assert.equal(result.calls[1].serverFailed, true);
    assert.equal(result.calls[1].clientFailed, false);
    assert.equal(result.failed, true);
    assert.equal(result.answer, 'done');
});

test('reject mismatched tool, arguments, server or missing trace', () => {
    assert.throws(() => summarize([call, end], []), /differ/);
    assert.throws(() => summarize([call, end], [{ ...read, tool: 'query_data' }]), /differ/);
    assert.throws(() => summarize([call, end], [{ ...read, arguments: {} }]), /differ/);
    const other = { ...call, item: { ...call.item, server: 'other' } };
    assert.throws(() => summarize([other, end], [read]), /differ/);
});

test('compare nested payloads by key and keep list order', () => {
    const args = { payload: { user_id: 'demo', setting_names: ['a', 'b'] } };
    const item = { ...call.item, arguments: args };
    const payload = { setting_names: ['a', 'b'], user_id: 'demo' };
    const trace = [{ ...read, arguments: { payload } }];
    assert.equal(summarize([{ ...call, item }, end], trace).repeats, 0);
    payload.setting_names.reverse();
    assert.throws(() => summarize([{ ...call, item }, end], trace), /differ/);
});

test('retain client timeout after the fixture successfully returned a result', () => {
    const error = { message: 'timeout' };
    const item = { ...call.item, status: 'failed', error };
    const result = summarize([{ ...call, item }, end], [{ ...read, failed: false }]);
    assert.equal(result.failed, true);
    assert.equal(result.calls[0].clientStatus, 'failed');
    assert.deepEqual(result.calls[0].clientError, error);
    assert.equal(result.calls[0].clientFailed, true);
    assert.equal(result.calls[0].serverFailed, false);
    assert.equal(result.calls[0].failed, true);
});

test('retain a client-only rejection followed by a successful retry', () => {
    const rejected = { ...call, item: { ...call.item, status: 'failed', error: { message: 'denied' } } };
    const result = summarize([rejected, call, end], [read]);
    assert.equal(result.repeats, 1);
    assert.equal(result.calls[0].serverFailed, null);
    assert.equal(result.calls[0].clientFailed, true);
    assert.equal(result.calls[1].failed, false);
    assert.equal(result.failed, true);
});

test('keep duplicate traces in order when both attempts reached the server', () => {
    const first = { ...call, item: { ...call.item, status: 'failed', error: { message: 'timeout' } } };
    const second = { ...call, item: { ...call.item, arguments: { section: 'column', name: 'schema_tools_guide' } } };
    const result = summarize([first, second, end], [{ ...read, failed: true }, { ...read, failed: false }]);
    assert.deepEqual(result.calls.map(c => c.serverFailed), [true, false]);
    assert.deepEqual(result.calls.map(c => c.failed), [true, false]);
    assert.equal(result.repeats, 1);
    assert.equal(result.failed, true);
});

test('reserve traces per signature only when a transport failure has no trace', () => {
    const failure = { ...call, item: { ...call.item, status: 'failed' } };
    const query = { tool: 'query_data', arguments: { mode: 'sql' } };
    const other = { ...call, item: { ...call.item, ...query } };
    const result = summarize([failure, other, failure, call, end],
        [{ ...read, failed: true }, read, query]);
    assert.deepEqual(result.calls.map(c => c.serverFailed), [null, false, true, false]);
    assert.equal(result.repeats, 2);
    assert.throws(() => summarize([failure, call, call, end], [read]), /differ/);
    assert.throws(() => summarize([failure, other, end], [read, read]), /differ/);
});

test('handle client errors, error results and reversed completion order', () => {
    const other = { tool: 'query_data', arguments: { mode: 'sql' }, failed: false };
    for (const failure of [{ status: 'failed' }, { error: { message: 'broken' } },
        { result: { is_error: true } }, { result: { isError: true } }]) {
        const item = { ...call.item, ...other, ...failure };
        const result = summarize([{ ...call, item }, call, end], [read, other]);
        assert.equal(result.calls[0].tool, 'query_data');
        assert.equal(result.calls[0].failed, true);
        assert.equal(result.calls[1].failed, false);
    }
});

function sampleBuild(t) {
    const root = mkdtempSync(join(tmpdir(), 'devkit-ab-test-'));
    t.after(() => rmSync(root, { recursive: true, force: true }));
    const dir = join(root, 'B');
    const bin = join(dir, 'src/DynamicsCrm.DevKit.Cli/bin/Debug/net10.0');
    mkdirSync(bin, { recursive: true });
    const dll = join(bin, 'DynamicsCrm.DevKit.Cli.dll');
    const guides = join(dir, 'mcp-guide-sections.json');
    const catalog = join(dir, 'mcp-tools-list.json');
    const file = join(dir, 'manifest.json');
    const sha = data => createHash('sha256').update(data).digest('hex');
    const revisions = JSON.parse(readFileSync(new URL('ab-revisions.json', import.meta.url)));
    const bytes = JSON.stringify({ guideSectionsSha256: sha('{}'), tools: [] });
    const manifest = { variant: 'B', commit: revisions.B, assemblyHash: sha('B'),
        guideHash: sha('{}'), catalogHash: sha(bytes) };
    writeFileSync(dll, 'B');
    writeFileSync(guides, '{}');
    writeFileSync(catalog, bytes);
    return { root, dll, guides, catalog, file, manifest };
}

test('verify the pinned revision and reject a swapped DLL even when both JSON files match', t => {
    const { root, file, manifest, dll } = sampleBuild(t);
    assert.throws(() => verifyBuild(root, 'B'), /Missing manifest/);
    for (const wrong of [{ variant: 'A' }, { commit: 'different' }]) {
        writeFileSync(file, JSON.stringify({ ...manifest, ...wrong }));
        assert.throws(() => verifyBuild(root, 'B'), /revision/);
    }
    writeFileSync(file, JSON.stringify(manifest));
    const build = verifyBuild(root, 'B');
    assert.equal(build.identity.commit, manifest.commit);
    assert.equal(build.identity.assemblyHash, manifest.assemblyHash);
    writeFileSync(dll, 'A');
    assert.throws(() => verifyBuild(root, 'B'), /Assembly SHA-256/);
});

test('reject changed guide or catalog bytes with the original DLL', t => {
    const { root, file, manifest, guides, catalog } = sampleBuild(t);
    writeFileSync(file, JSON.stringify(manifest));
    writeFileSync(guides, 'changed');
    assert.throws(() => verifyBuild(root, 'B'), /Guide SHA-256/);
    writeFileSync(catalog, 'changed');
    assert.throws(() => verifyBuild(root, 'B'), /Catalog SHA-256/);
});
