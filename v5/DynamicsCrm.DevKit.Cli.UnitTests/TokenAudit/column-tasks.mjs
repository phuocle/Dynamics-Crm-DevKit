import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { getEncoding } from 'js-tiktoken';

const encoding = getEncoding('o200k_base');
const tokens = text => encoding.encode(text).length;
const schema = 'schema_tools_guide';
const admin = 'instructions_for_manage_admin';

function advertisedGroups(tool) {
    const groups = [];
    for (const [, guide, index] of tool.description.matchAll(/^- docs:\/\/(\w+) \| sections: (.+)$/gm)) {
        for (const entry of index.split(';')) {
            const keys = entry.split('=').at(-1).split(',').map(key => key.trim());
            groups.push({ guide, keys });
        }
    }
    return groups;
}

// Fixed routes measure text, not client usage or routing accuracy.
function tasks(split, splitGuides) {
    const column = ['manage_schema', schema, 'column'];
    const formula = ['manage_schema', schema, 'column_formula'];
    const status = ['manage_schema', schema, 'column_status'];
    const withFormula = ['manage_schema', schema, 'column, column_formula'];
    return [
        ['Outside DevKit', []],
        ['Query with known inputs', ['query_data']],
        ['Column with known inputs', ['manage_schema']],
        ['Column type, format or deletion', [], column],
        ['Update formula', [], split ? formula : column],
        ['Create formula with type rules', [], split ? withFormula : column],
        ['Status transitions', [], split ? status : column],
        ['Find status via column', [], column, ...(split ? [status] : [])],
        ['Read all three topics', [], ...(split ? [withFormula, status] : [column])],
        ['Date format', [], ['manage_admin', admin, splitGuides ? 'user_setting_regional' : 'user_setting']],
        ['Prepare batch for 101 users', [], ['manage_admin', admin, 'user_setting_batches']],
        ['Check column and form fields', [], column, ['manage_ui', 'instructions_for_formxml', 'verify_fields']]
    ];
}

// One lookup per topic. The marker must be present in the section actually read.
// Combined lookups also account for extra arguments and calls.
function guideTasks(sections, splitGuides, groups, tools) {
    const lookup = (tool, guide, root) => (key, marker) => {
        const section = splitGuides ? key : root;
        if (!sections[guide + '/' + section]?.includes(marker))
            throw new Error('Missing ' + marker + ' in ' + guide + '/' + section);
        return [tool, guide, section];
    };
    const env = lookup('manage_admin', admin, 'env_settings');
    const user = lookup('manage_admin', admin, 'user_setting');
    const table = lookup('manage_schema', schema, 'table');
    const guide = 'instructions_for_manage_ribbon';
    const ribbon = lookup('manage_commanding', guide, 'operation_contract');
    // Pre-ApplicationRibbon exports have neither a dynamic section nor a reference to it.
    const key = guide + '/dynamic_flyout';
    const advertised = groups.get('manage_commanding')?.some(g => g.guide === guide && g.keys.includes('dynamic_flyout'));
    const referenced = sections[guide + '/operation_contract']?.includes('dynamic_flyout');
    const operations = tools.find(t => t.name === 'manage_commanding')?.inputSchema?.properties?.payload?.properties?.operations;
    const actions = operations?.items?.properties?.action?.enum ?? [];
    const dynamic = [];
    if (advertised || referenced || Object.hasOwn(sections, key) || actions.some(a => a.endsWith('_flyout_dynamic'))) {
        const text = sections[key];
        if (!advertised || typeof text !== 'string' ||
            !['add_flyout_dynamic', 'update_flyout_dynamic', 'populate_function'].every(marker => text.includes(marker)))
            throw new Error('Inconsistent Ribbon exports for ' + key);
        dynamic.push(['manage_commanding', guide, 'dynamic_flyout']);
    }
    return [
        ['AutoSave key', [], env('env_settings', 'is_auto_save_enabled')],
        ['Grid wildcards', [], env('env_apps_teams_ai', 'allow_leading_wildcards_in_grid_search')],
        ['OrgDB XML flag', [], env('env_orgdb', 'disable_empty_address_record_creation')],
        ['Form fill override', [], env('env_overrides', 'form_fill_assistance')],
        ['Allowed MCP clients', [], env('env_mcp_clients', 'allowedmcpclient')],
        ['Compare personal options', [], user('user_setting', 'source_user')],
        ['Date format', [], user('user_setting_regional', 'vi-VN (1066) uses 1')],
        ['Bulk confirmation', [], user('user_setting_bulk', 'Above 20 affected users')],
        ['List presets', [], user('user_setting_profiles', 'list_presets')],
        ['Create table', [], table('table', 'display_collection_name')],
        ['Table retention', [], table('table_options', 'is_retention_enabled')],
        ['Virtual events', [], table('table_virtual_events', 'on_external_created')],
        ['Delete table', [], table('table_delete', 'confirmDeleteTable')],
        ['Flyout fields', [], ribbon('operation_contract', 'add_flyout_static')],
        ['JS parameters', [], ribbon('ribbon_js', 'PrimaryControl')],
        ['Selection rules', [], ribbon('ribbon_rules', 'SelectionCountRule')],
        ['JS dependencies', [], ribbon('ribbon_dependencies', 'dependency_libraries')],
        ['Table with options', [], ['manage_schema', schema, splitGuides ? 'table, table_options' : 'table']],
        ['All environment settings', [], ...(splitGuides
            ? [['manage_admin', admin, 'env_settings, env_apps_teams_ai'],
                ['manage_admin', admin, 'env_orgdb, env_overrides, env_mcp_clients']]
            : [['manage_admin', admin, 'env_settings']])],
        ['All personal options', [], ['manage_admin', admin, splitGuides
            ? 'user_setting, user_setting_regional, user_setting_bulk, user_setting_profiles' : 'user_setting']],
        ['All table topics', [], ['manage_schema', schema, splitGuides
            ? 'table, table_options, table_virtual_events, table_delete' : 'table']],
        ['Full ribbon contract', [], ['manage_commanding', guide,
            splitGuides ? 'operation_contract, ribbon_js, ribbon_rules, ribbon_dependencies' : 'operation_contract'], ...dynamic]
    ];
}

export function measureTasks({ tools, guideSectionsSha256 }, sectionBytes, { guides = false } = {}) {
    const sections = JSON.parse(sectionBytes);
    const split = Object.hasOwn(sections, schema + '/column_formula');
    // The original combined baseline predates hashes. Require its old content and index together.
    if (guideSectionsSha256 != null) {
        if (createHash('sha256').update(sectionBytes).digest('hex') !== guideSectionsSha256)
            throw new Error('Guide SHA-256 mismatch. Export both files together.');
    } else if (split) {
        throw new Error('Missing guide SHA-256 for split sections. Export both files together.');
    }

    const groups = new Map(tools.map(tool => [tool.name, advertisedGroups(tool)]));
    for (const [key, field] of [['column_formula', 'raw_formula_definition'], ['column_status', 'allowed_transitions']]) {
        const advertised = groups.get('manage_schema')?.some(g => g.guide === schema && g.keys.includes(key));
        if (advertised !== split || Object.hasOwn(sections, schema + '/' + key) !== split ||
            !sections[schema + '/' + (split ? key : 'column')]?.includes(field))
            throw new Error('Inconsistent column exports for ' + key);
    }

    const splitGuides = Object.hasOwn(sections, admin + '/user_setting_regional');
    const advertised = groups.get('manage_admin')?.some(g => g.guide === admin && g.keys.includes('user_setting_regional'));
    const dateKey = splitGuides ? 'user_setting_regional' : 'user_setting';
    if (splitGuides !== advertised || !sections[admin + '/' + dateKey]?.includes('vi-VN (1066) uses 1'))
        throw new Error('Inconsistent date format exports for ' + dateKey);
    const routes = guides ? guideTasks(sections, splitGuides, groups, tools) : tasks(split, splitGuides);
    return routes.map(([task, names, ...calls]) => {
        const selected = new Set(names);
        let args = 0, markdown = 0;
        for (const [tool, name, section] of calls) {
            selected.add(tool);
            selected.add('read_instruction');
            const keys = section.split(', ');
            if (!groups.get(tool)?.some(g => g.guide === name && keys.every(key => g.keys.includes(key))))
                throw new Error(`${tool} does not advertise ${name} / ${section} in one group`);
            const content = keys.map(key => {
                const text = sections[name + '/' + key];
                if (!text) throw new Error('Missing section ' + name + '/' + key);
                return text;
            }).join('\n\n');
            if (keys.length > 4 || (keys.length > 1 && Buffer.byteLength(content) > 16384))
                throw new Error('Invalid section group for ' + task);
            args += tokens(JSON.stringify({ name, section }));
            markdown += tokens(content);
        }
        const definitions = tools.filter(tool => selected.has(tool.name));
        if (definitions.length !== selected.size) throw new Error('Missing tool for ' + task);
        const catalog = definitions.length ? tokens(JSON.stringify(definitions)) : 0;
        return { task, reads: calls.length, catalog, args, markdown, total: catalog + args + markdown };
    });
}

if (import.meta.main) {
    const dir = process.argv.slice(2).find(arg => arg !== '--guides') ?? '../bin/Debug/net10.0';
    const catalog = JSON.parse(readFileSync(join(dir, 'mcp-tools-list.json')));
    const sections = readFileSync(join(dir, 'mcp-guide-sections.json'));
    console.table(measureTasks(catalog, sections, { guides: process.argv.includes('--guides') }));
}
