import { appendFileSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { createHash } from 'node:crypto';
import { getEncoding } from 'js-tiktoken';
import { measureTasks } from './column-tasks.mjs';

const baseline = JSON.parse(readFileSync(new URL('baseline.json', import.meta.url), 'utf8'));
const encoding = getEncoding(baseline.encoding);
const tokens = text => encoding.encode(text).length;
const catalogCap = 20000;

export function measure(tools, sections) {
    // Measure the whole compact array separately. Token boundaries differ between objects.
    return {
        total: tokens(JSON.stringify(tools)),
        tools: Object.fromEntries(tools.map(tool => [tool.name, tokens(JSON.stringify(tool))])),
        sections: Object.fromEntries(Object.entries(sections).map(([key, text]) => [key, tokens(text)]))
    };
}

export function measureResults(samples) {
    return Object.fromEntries(Object.entries(samples).map(([name, result]) => {
        if (!result || result.isError || !result.content?.length || !result.structuredContent)
            throw Error('Invalid MCP result sample: ' + name);
        return [name, tokens(JSON.stringify(result))];
    }));
}

export function measureRun(dir) {
    const bytes = file => readFileSync(join(dir, file));
    const catalog = JSON.parse(bytes('mcp-tools-list.json'));
    const sections = bytes('mcp-guide-sections.json');
    if (createHash('sha256').update(sections).digest('hex') !== catalog.guideSectionsSha256)
        throw Error('Catalog and guide exports do not match');
    const tasks = {};
    for (const guides of [false, true]) {
        for (const { task, total } of measureTasks(catalog, sections, { guides }))
            tasks[(guides ? 'guide/' : 'task/') + task] = total;
    }
    return {
        ...measure(catalog.tools, JSON.parse(sections)),
        tasks,
        results: measureResults(JSON.parse(bytes('mcp-result-samples.json')))
    };
}

export function compare(current, base = baseline) {
    const rows = [];
    function add(name, before, after, limit, hardLimit) {
        const delta = before == null || after == null ? null : after - before;
        let status = 'ok';
        if (after == null) status = 'missing';
        else if (hardLimit != null && after > hardLimit) status = 'exceeded';
        else if (limit != null && after > limit) status = 'warning';
        else if (before == null) status = 'new';
        rows.push({ name, before, after, delta, limit, hardLimit, status });
    }
    add('tools/list', base.total, current.total, Math.floor(base.total * 105 / 100), catalogCap);
    for (const kind of ['tools', 'sections', 'tasks', 'results']) {
        const reference = { ...base[kind] };
        // P3.2 supplied the full responses. Each reduced variant must save at least 30% against that fixed sample.
        if (kind === 'results') {
            for (const [name, count] of Object.entries(reference)) reference[name + '/small'] = count;
        }
        const measured = current[kind] ?? {};
        for (const key of new Set([...Object.keys(reference), ...Object.keys(measured)])) {
            const before = reference[key];
            const percent = kind === 'results' && key.endsWith('/small') ? 70 : 110;
            const limit = kind === 'sections' ? 2000 : before == null ? null : Math.floor(before * percent / 100);
            add(kind === 'results' ? 'result/' + key : key, before, measured[key], limit);
        }
    }
    return rows;
}

if (import.meta.main) {
    const dir = process.argv[2] ?? '../bin/Debug/net10.0';
    const current = measureRun(dir);
    const rows = compare(current);
    const report = [
        `## MCP tokens · ${baseline.encoding} · baseline ${baseline.commit}`,
        'Compact tools/list, Markdown sections, lookup tasks and complete result samples. Explain growth before revising the baseline.',
        '', '| Item | Baseline | Current | Change | Warning above | Fail above | Status |',
        '|---|---:|---:|---:|---:|---:|---|'
    ];
    for (const { name, before, after, delta, limit, hardLimit, status } of rows) {
        const change = delta > 0 ? '+' + delta : delta ?? '—';
        report.push(`| ${name} | ${before ?? '—'} | ${after ?? '—'} | ${change} | ${limit ?? '—'} | ${hardLimit ?? '—'} | ${status} |`);
        if (status === 'missing' || status === 'exceeded') {
            console.error(status === 'missing' ? `::error::Missing MCP audit item: ${name}` :
                `::error::${name}: ${after} tokens exceed hard limit ${hardLimit}`);
            process.exitCode = 1;
        } else if (status === 'warning' || status === 'new') {
            console.warn(`::warning::${name}: ${after} tokens (${change} vs baseline, limit ${limit ?? 'not set'})`);
        }
    }
    console.log(`tools/list: ${current.total} tokens, ${rows.filter(row => ['warning', 'exceeded'].includes(row.status)).length} over budget`);
    const markdown = report.join('\n') + '\n';
    writeFileSync(join(dir, 'mcp-token-audit.md'), markdown);
    if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, markdown);
}
