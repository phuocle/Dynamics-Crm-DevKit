import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import test from 'node:test';
import { measureTasks } from './column-tasks.mjs';

function fixture(split) {
    const sections = {
        'schema_tools_guide/column': split ? 'column' : 'raw_formula_definition allowed_transitions',
        'instructions_for_manage_admin/user_setting': 'vi-VN (1066) uses 1',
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

// Keep the P2.2 route for old catalogs. In a split export, reading only the
// original section no longer answers the date question.
test('date lookup follows the advertised section containing the vi-VN example', () => {
    const { catalog, bytes } = fixture(true);
    const sections = JSON.parse(bytes);
    const admin = catalog.tools.find(tool => tool.name === 'manage_admin');
    const old = measureTasks(catalog, bytes).find(r => r.task === 'Date format');
    const key = 'instructions_for_manage_admin/user_setting_regional';
    sections[key] = sections['instructions_for_manage_admin/user_setting'];
    sections['instructions_for_manage_admin/user_setting'] = 'personal settings';
    function measure() {
        const updated = Buffer.from(JSON.stringify(sections));
        catalog.guideSectionsSha256 = createHash('sha256').update(updated).digest('hex');
        return measureTasks(catalog, updated).find(r => r.task === 'Date format');
    }
    assert.throws(measure, /Inconsistent date format/);
    admin.description = admin.description.replace('user_setting;', 'user_setting, user_setting_regional;');
    const current = measure();
    assert.equal(current.reads, 1);
    assert.equal(current.markdown, old.markdown);
    assert.ok(current.args > old.args);
    sections[key] = 'See another section';
    assert.throws(measure, /Inconsistent date format/);
    delete sections[key];
    assert.throws(measure, /Inconsistent date format/);
});

test('guide measurements require topic-specific evidence and respect multi-section limits', () => {
    const { catalog, bytes } = fixture(true);
    assert.throws(() => measureTasks(catalog, bytes, { guides: true }), /Missing is_auto_save_enabled/);
    const sections = JSON.parse(bytes);
    sections['schema_tools_guide/column'] = 'ế '.repeat(4100);
    const large = Buffer.from(JSON.stringify(sections));
    catalog.guideSectionsSha256 = createHash('sha256').update(large).digest('hex');
    assert.throws(() => measureTasks(catalog, large), /Invalid section group/);
});

function ribbonFixture() {
    const { catalog, bytes } = fixture(true);
    const sections = JSON.parse(bytes);
    const guide = 'instructions_for_manage_ribbon';
    const root = guide + '/operation_contract';
    const key = guide + '/dynamic_flyout';
    const ribbon = { name: 'manage_commanding', description: '- docs://' + guide + ' | sections: update=operation_contract' };
    catalog.tools.push(ribbon);
    catalog.tools[0].description += '; table';
    catalog.tools[1].description += '; env_settings';
    sections['schema_tools_guide/table'] = 'display_collection_name is_retention_enabled on_external_created confirmDeleteTable';
    sections['instructions_for_manage_admin/env_settings'] = 'is_auto_save_enabled allow_leading_wildcards_in_grid_search disable_empty_address_record_creation form_fill_assistance allowedmcpclient';
    sections['instructions_for_manage_admin/user_setting'] += ' source_user Above 20 affected users list_presets';
    sections[root] = 'add_flyout_static PrimaryControl SelectionCountRule dependency_libraries';
    function measure() {
        // Hash the changed data so the test exercises the contract, not the checksum.
        const data = Buffer.from(JSON.stringify(sections));
        catalog.guideSectionsSha256 = createHash('sha256').update(data).digest('hex');
        return measureTasks(catalog, data, { guides: true }).find(r => r.task === 'Full ribbon contract');
    }
    return { sections, ribbon, measure, key, root };
}

test('full Ribbon cost includes the separate dynamic guide while older catalogs still need one call', () => {
    const { sections, ribbon, measure, key } = ribbonFixture();
    const old = measure();
    assert.equal(old.reads, 1);
    sections[key] = 'add_flyout_dynamic update_flyout_dynamic populate_function';
    assert.throws(measure, /dynamic_flyout/);
    ribbon.description += '; dynamic_flyout';
    const current = measure();
    assert.equal(current.reads, 2);
    assert.ok(current.markdown > old.markdown && current.args > old.args);
});

test('full Ribbon cost rejects missing, empty or incomplete dynamic guides even with a matching hash', () => {
    const { sections, ribbon, measure, key, root } = ribbonFixture();
    sections[root] += ' See dynamic_flyout';
    assert.throws(measure, /dynamic_flyout/);
    ribbon.description += '; dynamic_flyout';
    assert.throws(measure, /dynamic_flyout/);
    for (const invalid of ['', '  ', null, {}, 'See operation_contract', 'add_flyout_dynamic update_flyout_dynamic']) {
        sections[key] = invalid;
        assert.throws(measure, /dynamic_flyout/);
    }
});

test('dynamic operations in the schema prevent silently falling back to the old Ribbon cost', () => {
    const { ribbon, measure } = ribbonFixture();
    const operations = { items: { properties: { action: { enum: ['add_flyout_dynamic'] } } } };
    ribbon.inputSchema = { properties: { payload: { properties: { operations } } } };
    assert.throws(measure, /dynamic_flyout/);
});
