import { appendFileSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { getEncoding } from 'js-tiktoken';

const baseline = JSON.parse(readFileSync(new URL('baseline.json', import.meta.url), 'utf8'));
const encoding = getEncoding(baseline.encoding);
const tokens = text => encoding.encode(text).length;

export function measure(tools, sections) {
    // Measure the whole compact array separately. Token boundaries differ between objects.
    return {
        total: tokens(JSON.stringify(tools)),
        tools: Object.fromEntries(tools.map(tool => [tool.name, tokens(JSON.stringify(tool))])),
        sections: Object.fromEntries(Object.entries(sections).map(([key, text]) => [key, tokens(text)]))
    };
}

export function compare(current, base = baseline) {
    const rows = [];
    function add(name, before, after, limit) {
        const delta = before == null || after == null ? null : after - before;
        let status = 'ok';
        if (after == null) status = 'missing';
        else if (limit != null && after > limit) status = 'warning';
        else if (before == null) status = 'new';
        rows.push({ name, before, after, delta, limit, status });
    }
    add('tools/list', base.total, current.total, Math.floor(base.total * 105 / 100));
    for (const kind of ['tools', 'sections']) {
        for (const key of new Set([...Object.keys(base[kind]), ...Object.keys(current[kind])])) {
            const before = base[kind][key];
            const limit = kind === 'sections' ? 2000 : before == null ? null : Math.floor(before * 110 / 100);
            add(key, before, current[kind][key], limit);
        }
    }
    return rows;
}

if (import.meta.main) {
    const dir = process.argv[2] ?? '../bin/Debug/net10.0';
    const read = file => JSON.parse(readFileSync(join(dir, file), 'utf8'));
    const current = measure(read('mcp-tools-list.json').tools, read('mcp-guide-sections.json'));
    const rows = compare(current);
    const report = [
        `## MCP tokens · ${baseline.encoding} · baseline ${baseline.commit}`,
        'Compact tools/list + separate Markdown sections. Explain growth before revising the baseline.',
        '', '| Tool or guide/key | Baseline | Current | Change | Limit | Status |',
        '|---|---:|---:|---:|---:|---|'
    ];
    for (const { name, before, after, delta, limit, status } of rows) {
        const change = delta > 0 ? '+' + delta : delta ?? '—';
        report.push(`| ${name} | ${before ?? '—'} | ${after ?? '—'} | ${change} | ${limit ?? '—'} | ${status} |`);
        if (status === 'missing') {
            console.error(`::error::Missing MCP tool or guide key: ${name}`);
            process.exitCode = 1;
        } else if (status === 'warning' || status === 'new') {
            console.warn(`::warning::${name}: ${after} tokens (${change} vs baseline, limit ${limit ?? 'not set'})`);
        }
    }
    console.log(`tools/list: ${current.total} tokens, ${rows.filter(row => row.status === 'warning').length} over budget`);
    const markdown = report.join('\n') + '\n';
    writeFileSync(join(dir, 'mcp-token-audit.md'), markdown);
    if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, markdown);
}
