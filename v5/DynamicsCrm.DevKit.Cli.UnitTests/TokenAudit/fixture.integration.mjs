// Run after prepare-ab.ps1 builds both pinned revisions. Never launches Codex.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { verifyBuild } from './client-ab.mjs';

const [root, pwsh] = process.argv.slice(2);
const fixture = fileURLToPath(new URL('fixture.ps1', import.meta.url));
const a = verifyBuild(root, 'A');
const b = verifyBuild(root, 'B');

function run({ catalog, dll }, requests) {
    const trace = join(root, 'fixture-' + randomUUID() + '.trace');
    const input = requests.map(([name, args], id) => JSON.stringify({
        jsonrpc: '2.0', id, method: 'tools/call', params: { name, arguments: args }
    })).join('\n') + '\n';
    const result = spawnSync(pwsh, ['-NoProfile', '-File', fixture, catalog, dll, trace], {
        input, encoding: 'utf8', windowsHide: true, timeout: 30000
    });
    if (result.error) throw result.error;
    return { ...result, trace };
}

function invoke(build, requests) {
    const { status, stderr, stdout, trace } = run(build, requests);
    assert.equal(status, 0, stderr);
    const replies = stdout.trim().split(/\r?\n/).map(line => JSON.parse(line));
    const events = readFileSync(trace, 'utf8').trim().split(/\r?\n/).map(line => JSON.parse(line));
    assert.equal(replies.length, requests.length);
    assert.equal(events.length, requests.length);
    return replies.map(({ id, result }, i) => {
        assert.equal(id, i);
        assert.deepEqual(events[i], { tool: requests[i][0], arguments: requests[i][1], failed: result.isError });
        return result;
    });
}

const guide = { name: 'schema_tools_guide', section: 'column_formula' };
test('reject catalog B with assembly A before responding to a tool call', () => {
    const result = run({ ...b, dll: a.dll }, [['read_instruction', guide]]);
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, /do not match the pinned/);
    assert.equal(result.stdout, '');
});

test('each pinned assembly serves its own embedded guide', () => {
    for (const build of [a, b]) {
        const [column, formula] = invoke(build, [['read_instruction', { ...guide, section: 'column' }],
            ['read_instruction', guide]]);
        assert.equal(column.isError, false);
        assert.equal(column.structuredContent.content.includes('raw_formula_definition'), build === a);
        assert.equal(formula.isError, build === a);
        if (build === b) assert.match(formula.structuredContent.content, /raw_formula_definition/);
    }
});

test('pass the original JSON types for both guide arguments to DevKit', () => {
    const requests = [], expected = [];
    for (const parameter of ['name', 'section']) {
        for (const [receivedType, value] of Object.entries({
            array: [guide[parameter]], number: 1, boolean: false, object: { key: guide[parameter] }
        })) {
            requests.push(['read_instruction', { ...guide, [parameter]: value }]);
            expected.push({ code: 'invalid_argument_type', parameter, receivedType });
        }
    }
    invoke(b, requests).forEach((reply, i) => {
        assert.equal(reply.isError, true);
        assert.deepEqual(reply.structuredContent.details, expected[i]);
    });
});

test('resolve every supplied user identifier and reject conflicting or malformed selectors', () => {
    const demo = 'demo@example.invalid', other = 'other@example.invalid';
    const valid = [{ target: demo }, { payload: { user_id: demo } }, { payload: { userId: demo } },
        { target: demo, payload: { user_id: demo.toUpperCase() } }];
    const invalid = [{}, { target: other }, { target: demo, payload: { user_id: other } },
        { target: other, payload: { user_id: demo } }, { target: demo, payload: { userId: other } },
        { target: demo, payload: { user_id: demo, userId: other } }, { target: demo, payload: { user_id: null } },
        { target: [demo] }, { payload: { user_id: [demo] } }, { target: '', payload: { user_id: demo } }];
    const requests = [...valid, ...invalid].map(args =>
        ['manage_admin', { resource: 'user_setting', action: 'detail', ...args }]);
    invoke(b, requests).forEach((reply, i) => {
        assert.equal(reply.isError, i >= valid.length, JSON.stringify(requests[i]));
        if (!reply.isError) assert.deepEqual(JSON.parse(reply.content[0].text), { locale_id: 1066 });
    });
});

const user = { resource: 'user_setting', action: 'detail', target: 'demo@example.invalid' };
const sql = { mode: 'sql', query: 'SELECT TOP 1 name FROM account' };

test('validate SQL row limits before TOP 1, including defaults and both boundaries', () => {
    const valid = [{}, { max_records: null }, { max_records: 1 }, { max_records: 50000 }];
    const invalid = [-1, 0, 50001, 2147483648].map(max_records => ({ max_records }));
    const requests = [...valid, ...invalid].map(options => ['query_data', { ...sql, ...options }]);
    for (const build of [a, b]) {
        invoke(build, requests).forEach((reply, i) => {
            assert.equal(reply.isError, i >= valid.length, JSON.stringify(requests[i]));
            if (reply.isError) assert.match(reply.content[0].text, /max_records.*1.*50000/);
            else assert.equal(JSON.parse(reply.content[0].text).records[0].name, 'Contoso');
        });
    }
});

test('normalize supported SQL export formats and reject unknown formats before returning data', () => {
    const valid = ['auto', 'none', 'csv', 'json', 'import_json', '  CsV ', ' IMPORT_JSON ', '', '   '];
    const invalid = ['unsupported', 'xml', 'jsonx', 'import-json'];
    const requests = [...valid, ...invalid].map(export_format => ['query_data', { ...sql, export_format }]);
    for (const build of [a, b]) {
        invoke(build, requests).forEach((reply, i) => {
            assert.equal(reply.isError, i >= valid.length, JSON.stringify(requests[i]));
            if (reply.isError) assert.match(reply.content[0].text, /Invalid export_format/);
        });
    }
});

test('treat null target like an omitted selector, but never treat blank target as null', () => {
    const payload = { user_id: user.target };
    const valid = [{ resource: user.resource, action: 'detail', payload },
        { ...user, target: null, payload }, { ...user, action: 'list', target: null, payload: { userId: user.target } }];
    const invalid = [{ ...user, target: '', payload }, { ...user, target: '  ', payload },
        { ...user, target: null, payload: { user_id: 'other@example.invalid' } },
        { ...user, target: null, payload: { user_id: null } },
        { ...user, target: 'other@example.invalid', payload }];
    const requests = [...valid, ...invalid].map(args => ['manage_admin', args]);
    for (const build of [a, b]) {
        invoke(build, requests).forEach((reply, i) => {
            assert.equal(reply.isError, i >= valid.length, JSON.stringify(requests[i]));
            if (!reply.isError) assert.deepEqual(JSON.parse(reply.content[0].text), { locale_id: 1066 });
        });
    }
});

test('replay the original settings pair against both builds and reject unknown detail keys', () => {
    const originalA = { ...user, payload: { setting_names: ['locale_id'] } };
    const requests = [originalA, user, { ...user, payload: {} },
        { ...user, action: 'list', payload: { user_id: user.target, extra: true } },
        { resource: user.resource, target: user.target, payload: { extra: 1 } },
        { ...user, entity_name: 'account' }, { ...user, solution_name: 'demo' }];
    for (const build of [a, b]) {
        const results = invoke(build, requests.map(args => ['manage_admin', args]));
        assert.equal(results[0].isError, true);
        assert.match(results[0].content[0].text, /setting_names/);
        assert.deepEqual(results.map(r => r.isError), [true, false, false, true, true, true, true]);
        assert.deepEqual(JSON.parse(results[1].content[0].text), { locale_id: 1066 });
    }
});

test('normalize user_id aliases and reject duplicate or contradictory identities', () => {
    const requests = [];
    for (const alias of ['UserId', 'USER_ID', 'userid', 'User_ID', 'user__id']) {
        requests.push({ resource: user.resource, payload: { [alias]: user.target } },
            { ...user, payload: { [alias]: 'other@example.invalid' } },
            { ...user, payload: { user_id: user.target, [alias]: user.target } },
            { ...user, payload: { [alias]: user.target, userId: 'other@example.invalid' } });
    }
    invoke(b, requests.map(args => ['manage_admin', args])).forEach((reply, i) => {
        assert.equal(reply.isError, i % 4 !== 0, JSON.stringify(requests[i]));
    });
});

test('require scalar string arguments before PowerShell compares SQL and settings values', () => {
    const requests = [];
    for (const [name, args, keys] of [['query_data', sql, ['mode', 'query']],
        ['manage_admin', user, ['resource', 'action']]]) {
        for (const key of keys) {
            for (const value of [[], [args[key]], [args[key], args[key]], {}, 1, false, null]) {
                requests.push([name, { ...args, [key]: value }]);
            }
        }
    }
    const results = invoke(b, [...requests, ['query_data', sql], ['manage_admin', user]]);
    results.forEach((reply, i) => assert.equal(reply.isError, i < requests.length, JSON.stringify(requests[i])));
});

test('validate other supplied top-level fields against the exported schema', () => {
    const invalid = [['query_data', { query: sql.query }], ['manage_admin', { target: user.target }],
        ['manage_admin', { ...user, payload: [] }], ['manage_admin', { ...user, env: ['test'] }],
        ['query_data', { ...sql, entities: [] }], ['query_data', { ...sql, get_all: 'false' }],
        ['query_data', { ...sql, max_records: [1] }], ['query_data', { ...sql, unknown: 'x' }]];
    const valid = [['query_data', { ...sql, max_records: 1, get_all: false, filter: null }],
        ['manage_admin', { ...user, env: null }]];
    invoke(b, [...invalid, ...valid]).forEach((reply, i) => assert.equal(reply.isError, i < invalid.length));
});
