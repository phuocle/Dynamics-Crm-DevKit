// Offline DevKit endpoint, real Codex CLI model requests. Usage counts are per whole turn.
import { spawnSync } from 'node:child_process';
import { existsSync, readFileSync, writeFileSync, mkdirSync, realpathSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createHash } from 'node:crypto';

const idle = 'Reply with just the number: 37 + 45. Use no tools.';
const guide = 'Use the DevKit MCP guide to verify the answer. Read the relevant section once and use the returned structuredContent.content. Do not execute the business action. ';
export const prompts = {
    idle,
    idle2: idle,
    settings: 'Read the personal settings for demo@example.invalid using DevKit. Return just the locale ID. Do not change anything.',
    query: 'Call the DevKit query tool once with mode sql and query "SELECT TOP 1 name FROM account". Return only the account name.',
    formula: guide + 'For updating a Power Fx column with a direct expression, give only the payload field and the result field containing the backup path.',
    status: guide + 'For statuscode on a single table, what field and JSON value specify a terminal status, and what field enables enforcement? Return only the two keys and their values.',
    date: guide + 'For vi-VN, what is the locale ID and short date format code for dd/MM/yyyy? Return the two numbers.',
    batch: guide + 'For copying personal settings to 101 users, give the preparation action, operation, apply action, plan lifetime, and required typed confirmation. Keep it under 65 words.',
    form: 'Use the DevKit MCP guides to check the column type matrix and the FormXML field verification rule. Read one relevant section from each guide, using structuredContent.content. Give the default max_length for a string and the tool and resource required before adding an existing field to a form. Do not modify anything. Keep it under 35 words.'
};

const hash = data => createHash('sha256').update(data).digest('hex');
const lines = text => text.split(/\r?\n/).filter(Boolean).map(line => JSON.parse(line));
const toml = path => JSON.stringify(realpathSync(path).replaceAll('\\', '/'));
const revisions = JSON.parse(readFileSync(new URL('ab-revisions.json', import.meta.url), 'utf8'));

export function verifyBuild(root, variant) {
    if (!Object.hasOwn(revisions, variant)) throw Error('Unknown build ' + variant);
    const dir = join(root, variant);
    const manifest = join(dir, 'manifest.json');
    if (!existsSync(manifest)) throw Error('Missing manifest.json. Rebuild with prepare-ab.ps1.');
    const { variant: label, commit, assemblyHash, catalogHash, guideHash } = JSON.parse(readFileSync(manifest));
    if (variant !== label || commit !== revisions[variant]) throw Error('Wrong A/B revision');
    const catalog = join(dir, 'mcp-tools-list.json');
    const dll = join(dir, 'src/DynamicsCrm.DevKit.Cli/bin/Debug/net10.0/DynamicsCrm.DevKit.Cli.dll');
    const bytes = readFileSync(catalog);
    if (hash(bytes) !== catalogHash) throw Error('Catalog SHA-256 mismatch');
    if (guideHash !== JSON.parse(bytes).guideSectionsSha256 ||
        guideHash !== hash(readFileSync(join(dir, 'mcp-guide-sections.json'))))
        throw Error('Guide SHA-256 mismatch');
    if (hash(readFileSync(dll)) !== assemblyHash) throw Error('Assembly SHA-256 mismatch');
    return { catalog, dll, identity: { commit, assemblyHash, catalogHash, guideHash } };
}

// Codex exec resume reports cumulative thread usage in the tested client.
export function turnUsage(usage, previous) {
    const tokens = {};
    for (const key of ['input_tokens', 'cached_input_tokens', 'output_tokens']) {
        const value = usage?.[key];
        const before = previous ? previous[key] : 0;
        if (!Number.isSafeInteger(value) || !Number.isSafeInteger(before) || before < 0 || value < before)
            throw Error('Invalid cumulative usage: ' + key);
        tokens[key] = value - before;
    }
    if (tokens.cached_input_tokens > tokens.input_tokens) throw Error('Invalid cached usage');
    return tokens;
}

export function summarize(events, calls, previous) {
    const last = events.at(-1);
    if (last?.type !== 'turn.completed' || !last.usage) throw Error('Missing turn.completed usage');
    const usage = last.usage;
    const turn = turnUsage(usage, previous);
    const items = events.filter(e => e.type === 'item.completed').map(e => e.item);
    const mcp = items.filter(item => item.type === 'mcp_tool_call');
    // Fixture JSON can reorder object keys at any depth. Array order remains significant.
    const signature = (tool, args) => JSON.stringify([tool, args ?? {}], (_, value) =>
        value && typeof value === 'object' && !Array.isArray(value)
            ? Object.fromEntries(Object.keys(value).sort().map(key => [key, value[key]]))
            : value);
    // Different tools can finish out of order. Preserve FIFO order within a
    // signature so a failed attempt cannot donate its trace to its own retry.
    const groups = new Map();
    const attempts = mcp.map(item => {
        if (item.server !== 'devkit') throw Error('MCP client and fixture traces differ');
        const key = signature(item.tool, item.arguments);
        if (!groups.has(key)) groups.set(key, { traces: [], missing: 0, next: 0 });
        const group = groups.get(key);
        group.missing++;
        return { item, group };
    });
    for (const call of calls) {
        const group = groups.get(signature(call.tool, call.arguments));
        if (!group || group.missing === 0) throw Error('MCP client and fixture traces differ');
        group.traces.push(call);
        group.missing--;
    }
    const matched = attempts.map(({ item, group }) => {
        const clientStatus = item.status ?? null;
        const clientError = item.error ?? null;
        // Only a deficit can indicate a denial before delivery. Attribute missing
        // traces to the earliest transport failures, never to completed calls.
        const undelivered = group.missing > 0 && (clientStatus === 'failed' || clientError !== null);
        if (undelivered) group.missing--;
        else if (group.next >= group.traces.length) throw Error('MCP client and fixture traces differ');
        const call = undelivered ? null : group.traces[group.next++];
        const resultIsError = item.result?.is_error === true || item.result?.isError === true;
        const clientFailed = clientStatus !== 'completed' || clientError !== null || resultIsError;
        const serverFailed = call ? call.failed === true : null;
        return { tool: item.tool, arguments: item.arguments, clientStatus, clientError,
            resultIsError, clientFailed, serverFailed,
            failed: clientFailed || serverFailed };
    });
    const answer = items.filter(item => item.type === 'agent_message').at(-1)?.text ?? '';
    const repeats = matched.length - groups.size;
    return { usage, turn, calls: matched, repeats, failed: matched.some(call => call.failed), answer };
}

if (import.meta.main) {
    const [folder, pwsh, ...jobs] = process.argv.slice(2);
    if (!jobs.length || !pwsh) throw Error('Usage: node client-ab.mjs <run-dir> <pwsh-path> <variant:task[:id]> ...');
    const root = realpathSync(folder);
    const cwd = join(root, 'client');
    mkdirSync(cwd, {recursive:true});
    const fixture = fileURLToPath(new URL('fixture.ps1', import.meta.url));
    const cli = spawnSync('codex', ['--version'], {encoding:'utf8'});
    if (cli.status !== 0) throw cli.error ?? Error(cli.stderr);
    const version = cli.stdout.trim();
    for (const job of jobs) {
        const [variant, task, id = '1', extra] = job.split(':');
        if (extra !== undefined || !['A', 'B', 'off'].includes(variant) || !Object.hasOwn(prompts, task) || !/^\d+$/.test(id))
            throw Error('Unknown job ' + job);
        const base = join(root, [variant,task,id].join('-'));
        const trace = base+'.trace';
        const follow = task === 'idle2';
        if (existsSync(base+'.json') || existsSync(trace) || existsSync(base+'-next.json')) throw Error('Choose a new trial ID: '+job);
        const args = ['exec','--ignore-user-config',...(follow ? [] : ['--ephemeral']),'--skip-git-repo-check','--sandbox','read-only',
            '--json','--color','never','-c','model_reasoning_effort="low"'];
        const model = process.env.DEVKIT_AB_MODEL;
        if (model) args.push('--model', model);
        let build;
        if (variant !== 'off') {
            const { catalog, dll, identity } = verifyBuild(root, variant);
            build = identity;
            const commandArgs = ['"-NoProfile"','"-File"',toml(fixture),toml(catalog),toml(dll),JSON.stringify(trace.replaceAll('\\','/'))];
            args.push('-c','mcp_servers.devkit={command='+toml(pwsh)+',args=['+commandArgs.join(',')+'],required=true,default_tools_approval_mode="approve"}');
        }
        let previous;
        function run(prompt, session) {
            const started = new Date().toISOString();
            const res = spawnSync('codex',[...args,...(session ? ['resume',session] : []),prompt],{
                cwd, input:'', encoding:'utf8', windowsHide:true, maxBuffer:8*1024*1024, timeout:150000
            });
            if (res.status !== 0) throw res.error ?? Error(job + ' ' + res.stderr.slice(-400) + res.stdout.slice(-350));
            const events = lines(res.stdout);
            const result = summarize(events, existsSync(trace) ? lines(readFileSync(trace,'utf8')) : [], previous);
            previous = result.usage;
            const thread = events.find(e => e.type === 'thread.started')?.thread_id;
            if (session && thread !== session) throw Error('Wrong thread resumed');
            const row = {variant,task,id,started,version,model:model ?? 'client default',...build,prompt,...result};
            const file = base + (session ? '-next.json' : '.json');
            writeFileSync(file,JSON.stringify(row,null,2)+'\n',{flag:'wx'});
            if (result.failed) {
                console.error(job, 'MCP failure recorded in', file);
                process.exitCode = 1;
            }
            console.log(job, result.turn.input_tokens, result.turn.cached_input_tokens, result.calls.map(c=>c.arguments?.section ?? c.tool).join('|'), result.answer.slice(0,90));
            return thread;
        }
        const session = run(prompts[task]);
        if (follow) {
            if (!session || existsSync(trace)) throw Error('Expected idle session without calls');
            run('Reply with just the number: 38 + 45. Use no tools.', session);
        }
    }
}
