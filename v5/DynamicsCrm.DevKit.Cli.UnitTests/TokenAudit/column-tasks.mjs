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
function tasks(split) {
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
        ['Date format', [], ['manage_admin', admin, 'user_setting']],
        ['Prepare batch for 101 users', [], ['manage_admin', admin, 'user_setting_batches']],
        ['Check column and form fields', [], column, ['manage_ui', 'instructions_for_formxml', 'verify_fields']]
    ];
}

export function measureTasks({ tools, guideSectionsSha256 }, sectionBytes) {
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

    return tasks(split).map(([task, names, ...calls]) => {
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
    const dir = process.argv[2] ?? '../bin/Debug/net10.0';
    const catalog = JSON.parse(readFileSync(join(dir, 'mcp-tools-list.json')));
    const sections = readFileSync(join(dir, 'mcp-guide-sections.json'));
    console.table(measureTasks(catalog, sections));
}
