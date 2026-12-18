import assert from 'node:assert/strict';
import test from 'node:test';
import { compare, measure, measureResults } from './audit.mjs';

test('thresholds are inclusive and missing guide keys are distinct from warnings', () => {
    const base = { total: 19020, tools: { sample: 100 }, sections: { 'guide/key': 1800 } };
    const current = { total: 19971, tools: { sample: 110 }, sections: { 'guide/key': 2000 } };
    assert.deepEqual(compare(current, base).map(row => row.status), ['ok', 'ok', 'ok']);
    current.total++;
    current.tools.sample++;
    current.sections['guide/key']++;
    const rows = compare(current, base);
    assert.deepEqual(rows.map(row => row.status), ['warning', 'warning', 'warning']);
    assert.deepEqual(rows.map(row => row.delta), [952, 11, 201]);
    delete current.sections['guide/key'];
    assert.equal(compare(current, base).at(-1).status, 'missing');
});

test('inflated tool and Markdown payloads trigger all three warnings', () => {
    const sample = text => measure([{ name: 'sample', description: text }], { 'guide/key': text });
    const rows = compare(sample(' example'.repeat(2200)), sample(' example'));
    assert.deepEqual(rows.map(row => row.name), ['tools/list', 'sample', 'guide/key']);
    assert.ok(rows.every(row => row.status === 'warning' && row.delta > 0));
});

test('20,000 is allowed with a warning, 20,001 fails even with a higher reference', () => {
    const status = (total, ref = 19020) => compare({ total }, { total: ref })[0].status;
    assert.equal(status(19971), 'ok');
    assert.equal(status(19972), 'warning');
    assert.equal(status(20000), 'warning');
    assert.equal(status(20001), 'exceeded');
    assert.equal(status(20001, 21000), 'exceeded');
});

test('a smaller sample must save 30% against the fixed P3.2 result, independently of default growth', () => {
    const base = { total: 100, results: { view: 100 }, tasks: { lookup: 100 } };
    const current = { total: 100, results: { view: 110, 'view/small': 70 }, tasks: { lookup: 110 } };
    const statuses = () => compare(current, base).map(row => row.status);
    assert.deepEqual(statuses(), ['ok', 'ok', 'ok', 'ok']);
    current.results.view++;
    current.results['view/small']++;
    current.tasks.lookup++;
    assert.deepEqual(statuses(), ['ok', 'warning', 'warning', 'warning']);
    delete current.results['view/small'];
    delete current.tasks.lookup;
    assert.deepEqual(statuses(), ['ok', 'missing', 'warning', 'missing']);
});

test('measure both content channels and reject unsuccessful results', () => {
    const ok = { content: [{ type: 'text', text: 'summary' }], structuredContent: { rows: [] } };
    const count = sample => measureResults({ sample }).sample;
    assert.ok(count({ ...ok, structuredContent: { rows: Array(500).fill('abc') } }) > count(ok));
    assert.ok(count({ ...ok, content: [{ type: 'text', text: 'detail '.repeat(500) }] }) > count(ok));
    assert.throws(() => count({ ...ok, isError: true }), /Invalid MCP result/);
    assert.throws(() => count({ ...ok, content: [] }), /Invalid MCP result/);
    assert.throws(() => count({ ...ok, structuredContent: null }), /Invalid MCP result/);
});
