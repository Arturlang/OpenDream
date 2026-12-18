'use strict';
// Drives lib/session.js as VS Code would, against real OpenDream binaries, and checks that every process it
// started is gone after each way a session can end. No VS Code needed.
//
//   node test/session_test.js <OpenDream build or release folder> <scratch dir> [--no-client]
//
// The world is tools/odharness/regress/cases/od_debugger (case.dm + lib.dm), compiled into the scratch dir.
// Clients get their own config file (ROBUST_CONFIG_FILE) and open in the background (ROBUST_WINDOW_BACKGROUND).
const cp = require('child_process');
const fs = require('fs');
const path = require('path');
const paths = require('../lib/paths');
const { OdSession } = require('../lib/session');
const { alive } = require('../lib/proc');

const [odRoot, scratch] = process.argv.slice(2);
const withClient = !process.argv.includes('--no-client');
const caseDir = path.resolve(__dirname, '../../odharness/regress');
const results = [];
const check = (name, ok, detail) => {
    results.push([name, ok]);
    console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${detail ? ' (' + detail + ')' : ''}`);
};
const sleep = ms => new Promise(r => setTimeout(r, ms));

async function until(cond, ms, step = 50) {
    const end = Date.now() + ms;
    while (Date.now() < end) {
        if (cond())
            return true;
        await sleep(step);
    }
    return cond();
}

function compileWorld(bins) {
    fs.mkdirSync(scratch, { recursive: true });
    fs.copyFileSync(path.join(caseDir, 'lib.dm'), path.join(scratch, 'lib.dm'));
    fs.copyFileSync(path.join(caseDir, 'cases/od_debugger/case.dm'), path.join(scratch, 'case.dm'));
    fs.writeFileSync(path.join(scratch, 'scene.dme'), '#include "lib.dm"\n#include "case.dm"\n');
    const r = cp.spawnSync(bins.compiler, ['--suppress-unimplemented', '--define', 'CBT', 'scene.dme'], { cwd: scratch, encoding: 'utf8' });
    if (r.status !== 0)
        throw new Error('compile failed: ' + r.stdout);
    return path.join(scratch, 'scene.json');
}

function bpLine(mark) {
    const lines = fs.readFileSync(path.join(scratch, 'case.dm'), 'utf8').split(/\r?\n/);
    return lines.findIndex(l => l.includes(`// BP:${mark}`)) + 1;
}

/** A fake VS Code: sends requests, collects responses and events */
class FakeVsc {
    constructor(cfg) {
        this.seq = 1;
        this.waiters = [];
        this.events = [];
        this.responses = {};
        this.session = new OdSession(cfg, msg => this.receive(msg), line => this.logLines.push(line));
        this.logLines = [];
    }

    receive(msg) {
        if (msg.type === 'response')
            this.responses[msg.request_seq] = msg;
        else
            this.events.push(msg);
        for (const w of this.waiters.splice(0))
            w();
    }

    async request(command, args, ms = 30000) {
        const seq = this.seq++;
        this.session.handle({ seq, type: 'request', command, arguments: args });
        if (!await until(() => this.responses[seq], ms))
            throw new Error(`no response to ${command}`);
        const r = this.responses[seq];
        if (!r.success)
            throw new Error(`${command} failed: ${r.message}`);
        return r.body || {};
    }

    async event(name, ms = 30000) {
        const ok = await until(() => this.events.some(e => e.event === name), ms);
        if (!ok)
            throw new Error(`no ${name} event`);
        const i = this.events.findIndex(e => e.event === name);
        return this.events.splice(i, 1)[0];
    }
}

function cmd(c) {
    fs.writeFileSync(path.join(scratch, 'cmd.tmp'), c + '\n');
    fs.renameSync(path.join(scratch, 'cmd.tmp'), path.join(scratch, 'cmd.txt'));
}

/** The server's child processes (OpenDreamServer runs the world in a child, new after each world.Reboot()) */
function childPids(pid) {
    const ps = `Get-CimInstance Win32_Process -Filter 'ParentProcessId=${pid}' | ForEach-Object { $_.ProcessId }`;
    const r = cp.spawnSync('powershell', ['-NoProfile', '-Command', ps], { encoding: 'utf8', windowsHide: true });
    return (r.stdout || '').split(/\s+/).filter(Boolean).map(Number);
}

async function allGone(pids, ms = 10000) {
    return until(() => pids.every(p => !alive(p)), ms, 100);
}

function makeCfg(bins, json, noDebug, port) {
    return {
        serverExe: bins.server, clientExe: bins.client, json, cwd: scratch, serverPort: port,
        clients: withClient ? 1 : 0, serverCvars: [], clientCvars: [], breakOnRuntime: false,
        noDebug, stopOnEntry: false, endWhenClientsClose: true,
    };
}

async function startDebug(bins, json, port) {
    const v = new FakeVsc(makeCfg(bins, json, false, port));
    const caps = await v.request('initialize', { adapterID: 'opendream-od', linesStartAt1: true, pathFormat: 'path' }, 120000);
    await v.event('initialized', 30000);
    await v.request('launch', { type: 'opendream-od', request: 'launch' }, 120000);
    return { v, caps };
}

async function configure(v, lines) {
    await v.request('setBreakpoints', { source: { path: path.join(scratch, 'case.dm') }, breakpoints: lines.map(line => ({ line })) });
    await v.request('setExceptionBreakpoints', { filters: [] });
    await v.request('configurationDone');
}

async function main() {
    const bins = paths.resolve(odRoot);
    // Test clients: own config, no focus, no sound (as tools/odharness/odh.py spawn)
    process.env.ROBUST_CONFIG_FILE = path.join(scratch, 'client_config_test.toml');
    process.env.ROBUST_WINDOW_BACKGROUND = '1';
    process.env.ROBUST_CVAR_audio__mastervolume = '0';
    const json = compileWorld(bins);
    const port = 26700 + Math.floor(Math.random() * 200);

    // 1. Debug: breakpoint, then Stop (disconnect) ends server and client
    {
        const { v, caps } = await startDebug(bins, json, port);
        const filter = (caps.exceptionBreakpointFilters || [])[0];
        check('runtime filter default off', filter && filter.filter === 'runtimes' && filter.default === false);
        await configure(v, [bpLine('outer_call')]);
        if (withClient)
            check('client started after ready', await until(() => v.session.clients.length === 1, 60000));
        cmd('outer');
        const stop = await v.event('stopped', 30000);
        const st = await v.request('stackTrace', { threadId: stop.body.threadId });
        check('breakpoint hit through the extension adapter', st.stackFrames[0].line === bpLine('outer_call'));
        const pids = v.session.pids();
        const t0 = Date.now();
        await v.request('disconnect', { terminateDebuggee: true });
        check('stop ends every process', await allGone(pids), `${pids.length} pids, ${Date.now() - t0} ms`);
        await v.event('terminated', 5000);
    }

    // 2. The server crashes: the session ends and the client goes too
    {
        const { v } = await startDebug(bins, json, port);
        await configure(v, []);
        if (withClient)
            await until(() => v.session.clients.length === 1, 60000);
        const pids = v.session.pids();
        cp.spawnSync('taskkill', ['/PID', String(v.session.server.pid), '/F']);
        await v.event('terminated', 10000);
        check('server crash ends the session and its client', await allGone(pids));
    }

    // 3. Run without debugging (Ctrl+F5): no adapter, Stop still ends everything
    {
        const v = new FakeVsc(makeCfg(bins, json, true, port));
        await v.request('initialize', { adapterID: 'opendream-od' });
        await v.request('launch', {});
        await v.request('configurationDone');
        const up = await until(() => v.logLines.some(l => /Server Version .* -> Ready/.test(l)), 120000);
        check('noDebug world starts', up, up ? '' : v.logLines.slice(-8).join(' | '));
        if (withClient)
            check('noDebug client started', await until(() => v.session.clients.length === 1, 30000));
        const pids = v.session.pids();
        await v.request('disconnect', {});
        check('noDebug stop ends every process', await allGone(pids));
    }

    // 4. Closing the game window ends the session (and the server)
    if (withClient) {
        const { v } = await startDebug(bins, json, port);
        await configure(v, []);
        await until(() => v.session.clients.length === 1, 60000);
        const pids = v.session.pids();
        cp.spawnSync('taskkill', ['/PID', String(v.session.clients[0].pid), '/F']);
        await v.event('terminated', 10000);
        check('closing the client ends the session', await allGone(pids));
    }

    // 6. world.Reboot(): the session goes on with the new server process, the breakpoints set before still hit,
    // and Stop then ends the host and its new child
    {
        const { v } = await startDebug(bins, json, port);
        await configure(v, [bpLine('outer_call')]);
        if (withClient)
            await until(() => v.session.clients.length === 1, 60000);
        const host = v.session.server.pid;
        const first = childPids(host);
        cmd('reboot');
        const back = await until(() => v.session.connects === 2 && v.session.sock && !v.session.replaying, 60000);
        const now = childPids(host);
        check('reboot: the debugger connects to the new server', back && !v.session.ended,
            `connects ${v.session.connects}, server children ${JSON.stringify(first)} then ${JSON.stringify(now)}`);
        check('reboot: no second initialized event', !v.events.some(e => e.event === 'initialized'));
        cmd('outer');
        const stop = await v.event('stopped', 30000);
        const st = await v.request('stackTrace', { threadId: stop.body.threadId });
        check('reboot: a breakpoint set before the reboot hits', st.stackFrames[0].line === bpLine('outer_call'));
        const pids = [...v.session.pids(), ...now];
        await v.request('disconnect', { terminateDebuggee: true });
        check('reboot: stop ends every process', await allGone(pids), JSON.stringify(pids));
        await v.event('terminated', 5000);
    }

    // 5. The extension host dies (VS Code killed): the guard kills the server and client
    {
        const host = cp.spawn(process.execPath, [__filename, odRoot, scratch, '--host-child', String(port), ...(withClient ? [] : ['--no-client'])],
            { stdio: ['ignore', 'pipe', 'inherit'] });
        let pids = null;
        host.stdout.on('data', d => {
            const m = /PIDS (.*)/.exec(d.toString());
            if (m)
                pids = JSON.parse(m[1]);
        });
        await until(() => pids, 120000);
        cp.spawnSync('taskkill', ['/PID', String(host.pid), '/F']);  // the host only, not its tree
        check('host killed: guard ends server and client', pids && await allGone(pids, 15000), JSON.stringify(pids));
    }

    const failed = results.filter(r => !r[1]).length;
    console.log(`${results.length - failed}/${results.length} pass`);
    process.exit(failed ? 1 : 0);
}

async function hostChild() {
    const bins = paths.resolve(odRoot);
    process.env.ROBUST_CONFIG_FILE = path.join(scratch, 'client_config_test.toml');
    process.env.ROBUST_WINDOW_BACKGROUND = '1';
    const port = parseInt(process.argv[process.argv.indexOf('--host-child') + 1], 10);
    const { v } = await startDebug(bins, path.join(scratch, 'scene.json'), port);
    await configure(v, []);
    if (withClient)
        await until(() => v.session.clients.length === 1, 60000);
    await sleep(1500);  // the guard reads its file at the end; let it write
    console.log('PIDS ' + JSON.stringify(v.session.pids()));
    setInterval(() => {}, 1000);
}

if (process.argv.includes('--host-child'))
    hostChild().catch(e => { console.error(e); process.exit(2); });
else
    main().catch(e => { console.error('FAIL', e.message); process.exit(1); });
