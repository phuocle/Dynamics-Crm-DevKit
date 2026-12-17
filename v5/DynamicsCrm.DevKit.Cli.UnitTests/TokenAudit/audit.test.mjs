import assert from 'node:assert/strict';
import test from 'node:test';
import { compare, measure } from './audit.mjs';

test('thresholds are inclusive and missing guide keys are distinct from warnings', () => {
    const base = { total: 23431, tools: { sample: 100 }, sections: { 'guide/key': 1800 } };
    const current = { total: 24602, tools: { sample: 110 }, sections: { 'guide/key': 2000 } };
    assert.deepEqual(compare(current, base).map(row => row.status), ['ok', 'ok', 'ok']);
    current.total++;
    current.tools.sample++;
    current.sections['guide/key']++;
    const rows = compare(current, base);
    assert.deepEqual(rows.map(row => row.status), ['warning', 'warning', 'warning']);
    assert.deepEqual(rows.map(row => row.delta), [1172, 11, 201]);
    delete current.sections['guide/key'];
    assert.equal(compare(current, base).at(-1).status, 'missing');
});

test('inflated tool and Markdown payloads trigger all three warnings', () => {
    const sample = text => measure([{ name: 'sample', description: text }], { 'guide/key': text });
    const rows = compare(sample(' example'.repeat(2200)), sample(' example'));
    assert.deepEqual(rows.map(row => row.name), ['tools/list', 'sample', 'guide/key']);
    assert.ok(rows.every(row => row.status === 'warning' && row.delta > 0));
});
