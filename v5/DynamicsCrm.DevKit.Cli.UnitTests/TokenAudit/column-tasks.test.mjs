import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import test from 'node:test';
import { measureTasks } from './column-tasks.mjs';

function fixture(split) {
    const sections = {
        'schema_tools_guide/column': split ? 'column' : 'raw_formula_definition allowed_transitions',
        'instructions_for_manage_admin/user_setting': 'date format',
        'instructions_for_manage_admin/user_setting_batches': 'batch',
        'instructions_for_formxml/verify_fields': 'fields'
    };
    if (split) {
        sections['schema_tools_guide/column_formula'] = 'raw_formula_definition';
        sections['schema_tools_guide/column_status'] = 'allowed_transitions';
    }
    const tool = (name, guide, index) => ({ name, description: `- docs://${guide} | sections: ${index}` });
    const catalog = { tools: [
        tool('manage_schema', 'schema_tools_guide', split ? 'column, column_formula; column_status' : 'column'),
        tool('manage_admin', 'instructions_for_manage_admin', 'user_setting; user_setting_batches'),
        tool('manage_ui', 'instructions_for_formxml', 'checks=verify_fields, before_changes'),
        { name: 'query_data', description: '' }, { name: 'read_instruction', description: '' }
    ] };
    const bytes = Buffer.from(JSON.stringify(sections));
    if (split) catalog.guideSectionsSha256 = createHash('sha256').update(bytes).digest('hex');
    return { catalog, bytes };
}

test('both the original baseline and the hashed split export support all twelve tasks', () => {
    for (const split of [false, true]) {
        const { catalog, bytes } = fixture(split);
        const rows = measureTasks(catalog, bytes);
        assert.equal(rows.length, 12);
        assert.equal(rows.find(r => r.task === 'Read all three topics').reads, split ? 2 : 1);
        assert.equal(rows.find(r => r.task === 'Outside DevKit').total, 0);
    }
});

test('mixed exports and changed Markdown fail before reporting task costs', () => {
    const old = fixture(false), current = fixture(true);
    assert.throws(() => measureTasks(old.catalog, current.bytes), /Missing guide SHA-256/);
    assert.throws(() => measureTasks(current.catalog, old.bytes), /SHA-256 mismatch/);
    assert.throws(() => measureTasks(current.catalog, current.bytes.toString().replace('batch"', 'changed"')), /SHA-256 mismatch/);
    delete current.catalog.guideSectionsSha256;
    assert.throws(() => measureTasks(current.catalog, old.bytes), /Inconsistent column exports/);
});

test('a task can use only keys advertised together by the expected tool and guide', () => {
    const { catalog, bytes } = fixture(true);
    const [schema, admin, ui] = catalog.tools;
    schema.description = schema.description.replace('column, column_formula', 'column; column_formula');
    assert.throws(() => measureTasks(catalog, bytes), /in one group/);
    schema.description = schema.description.replace('column; column_formula', 'column, column_formula');
    admin.description += '\n' + ui.description;
    ui.description = ui.description.replace('instructions_for_formxml', 'instructions_for_views');
    assert.throws(() => measureTasks(catalog, bytes), /manage_ui does not advertise instructions_for_formxml/);
});
