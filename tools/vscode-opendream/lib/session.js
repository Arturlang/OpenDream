'use strict';
// The debug adapter VS Code talks to (inline, in the extension host). It owns the server and client
// processes of one session and passes DAP messages through to OpenDream's own adapter in the server
// (OpenDreamRuntime/Procs/DebugAdapter), which connects back to a port we listen on.
// No vscode import here: tests drive it from plain node (test/session_test.js).
const net = require('net');
const path = require('path');
const { killTree, Guard, start } = require('./proc');

const ODREADY = '$opendream/ready';

class OdSession {
    /**
     * cfg: {serverExe, clientExe, json, cwd, serverPort, clients, serverCvars, clientCvars, breakOnRuntime,
     *       noDebug, stopOnEntry, endWhenClientsClose}
     * send(msg): to VS Code. log(text): the output channel.
     */
    constructor(cfg, send, log) {
        this.cfg = cfg;
        this.sendToVsc = send;
        this.log = log || (() => {});
        this.seq = 1;
        this.server = null;
        this.clients = [];
        this.sock = null;
        this.listener = null;
        this.pending = [];  // VS Code messages before the server connected
        this.ended = false;
        this.stopping = false;
        this.clientsStarted = false;
        this.guard = new Guard();  // starts with the first process
        this.timers = [];
        // world.Reboot(): a new server process connects again; it gets the setup VS Code gave the first one
        this.setup = { launch: null, breakpoints: new Map(), functionBreakpoints: null, exceptions: null, done: null };
        this.replaySeq = 1000000000;
        this.replayed = new Set();
        this.replaying = false;
        this.connects = 0;
        this.reconnectTimer = null;
    }

    // --- to VS Code ---
    event(name, body) {
        this.sendToVsc({ seq: this.seq++, type: 'event', event: name, body });
    }

    respond(req, body, error) {
        const r = { seq: this.seq++, type: 'response', request_seq: req.seq, command: req.command, success: !error };
        if (error)
            r.message = error;
        if (body !== undefined)
            r.body = body;
        this.sendToVsc(r);
    }

    output(text, category) {
        this.event('output', { category: category || 'console', output: text.endsWith('\n') ? text : text + '\n' });
    }

    // --- from VS Code ---
    handle(msg) {
        if (msg.type !== 'request')
            return;
        try {
            this.cfg.noDebug ? this.handleNoDebug(msg) : this.handleDebug(msg);
        } catch (e) {
            this.respond(msg, undefined, String(e && e.message || e));
        }
    }

    handleNoDebug(req) {
        switch (req.command) {
            case 'initialize':
                this.respond(req, { supportsConfigurationDoneRequest: true, supportsTerminateRequest: true });
                this.event('initialized');
                break;
            case 'launch':
                this.startServer(false);
                this.respond(req);
                break;
            case 'disconnect':
            case 'terminate':
                this.respond(req);
                this.stop('stopped');
                break;
            case 'threads':
                this.respond(req, { threads: [] });
                break;
            default:
                this.respond(req);
        }
    }

    handleDebug(req) {
        if (req.command === 'initialize') {
            this.initializeRequest = req;
            this.startServer(true);
        } else if (req.command === 'launch') {
            req.arguments = Object.assign({}, req.arguments, { json_path: this.cfg.json, stopOnEntry: !!this.cfg.stopOnEntry });
            this.setup.launch = req;
        } else if (req.command === 'setBreakpoints') {
            const source = req.arguments && req.arguments.source;
            this.setup.breakpoints.set(source && (source.path || source.name), req);
        } else if (req.command === 'setFunctionBreakpoints') {
            this.setup.functionBreakpoints = req;
        } else if (req.command === 'setExceptionBreakpoints') {
            this.setup.exceptions = req;
        } else if (req.command === 'configurationDone') {
            this.setup.done = req;
        } else if ((req.command === 'disconnect' || req.command === 'terminate') && !this.sock) {
            this.respond(req);
            this.stop('stopped');
            return;
        }

        if (req.command === 'disconnect' || req.command === 'terminate') {
            // The server shuts itself down; kill what is left after a grace time
            this.stopping = true;
            this.timers.push(setTimeout(() => this.stop('stopped'), 3000));
        }

        this.toServer(req);
    }

    toServer(msg) {
        if (!this.sock) {
            this.pending.push(msg);
            return;
        }
        const body = Buffer.from(JSON.stringify(msg), 'utf8');
        this.sock.write(`Content-Length: ${body.length}\r\n\r\n`);
        this.sock.write(body);
    }

    // --- from the server's adapter ---
    fromServer(msg) {
        // The answers to a replayed setup: VS Code had its own from the first server
        if (msg.type === 'response' && this.replayed.delete(msg.request_seq)) {
            if (this.replayed.size === 0)
                this.replaying = false;
            if (!msg.success)
                this.output(`After world.Reboot(): ${msg.command} failed: ${msg.message}`, 'important');
            return;
        }
        if (msg.type === 'event' && msg.event === 'initialized' && this.replaying)
            return;
        if (msg.type === 'response' && msg.command === 'initialize' && msg.success && msg.body) {
            for (const f of msg.body.exceptionBreakpointFilters || []) {
                if (f.filter === 'runtimes')
                    f.default = !!this.cfg.breakOnRuntime;
            }
        }
        if (msg.type === 'event' && msg.event === ODREADY) {
            this.startClients(msg.body && msg.body.gamePort);
            return;
        }
        if (msg.type === 'response' && (msg.command === 'disconnect' || msg.command === 'terminate'))
            this.stopping = true;
        this.sendToVsc(msg);
    }

    readFrom(sock) {
        let buf = Buffer.alloc(0);
        sock.on('data', chunk => {
            buf = Buffer.concat([buf, chunk]);
            while (true) {
                const headEnd = buf.indexOf('\r\n\r\n');
                if (headEnd < 0)
                    return;
                const m = /Content-Length:\s*(\d+)/i.exec(buf.slice(0, headEnd).toString('ascii'));
                const len = m ? parseInt(m[1], 10) : 0;
                if (buf.length < headEnd + 4 + len)
                    return;
                const body = buf.slice(headEnd + 4, headEnd + 4 + len).toString('utf8');
                buf = buf.slice(headEnd + 4 + len);
                try {
                    this.fromServer(JSON.parse(body));
                } catch (e) {
                    this.log(`[adapter] bad message: ${e.message}`);
                }
            }
        });
    }

    // --- processes ---
    serverArgs(debugPort) {
        const args = ['--cvar', `net.port=${this.cfg.serverPort}`, '--cvar', 'net.bindto=127.0.0.1'];
        if (debugPort)
            args.push('--cvar', `opendream.debug_adapter_launched=${debugPort}`);
        else
            args.push('--cvar', `opendream.json_path=${this.cfg.json}`);
        for (const c of this.cfg.serverCvars || [])
            args.push('--cvar', c);
        return args;
    }

    startServer(debug) {
        if (debug) {
            // Open for the whole session: after a world.Reboot() the new server process connects to the same port
            this.listener = net.createServer(sock => {
                if (this.sock || this.ended) {
                    sock.destroy();
                    return;
                }
                this.sock = sock;
                this.connects++;
                sock.setNoDelay(true);
                this.readFrom(sock);
                // A reset when the server dies; 'close' follows
                sock.on('error', e => this.log(`[adapter] ${e.message}`));
                sock.on('close', () => this.serverClosed(sock));
                if (this.connects > 1) {
                    this.replaySetup();
                } else {
                    const req = this.initializeRequest;
                    req.arguments = Object.assign({}, req.arguments, { adapterID: 'opendream' });
                }
                for (const m of this.pending.splice(0))
                    this.toServer(m);
            });
            this.listener.on('error', e => this.fail(`Debugger port: ${e.message}`));
            this.listener.listen(0, '127.0.0.1', () => this.spawnServer(this.listener.address().port));
            // The server takes a few seconds to start; a minute without a connection is a failed start
            this.timers.push(setTimeout(() => {
                if (!this.sock && !this.ended)
                    this.fail('The server did not connect to the debugger within 120 s; see the OpenDream output.');
            }, 120000));
        } else {
            this.spawnServer(0);
        }
    }

    serverClosed(sock) {
        if (this.sock === sock)
            this.sock = null;
        if (this.stopping || this.ended || !this.server || this.server.exitCode !== null) {
            this.stop(this.stopping ? 'stopped' : 'the server closed the debugger connection');
            return;
        }
        // The server process (OpenDreamServer's reboot host) lives on: a world.Reboot(). A crash ends it, and
        // its 'exit' ends the session.
        this.output('The server closed the debugger connection (world.Reboot()?): waiting for the new world.', 'console');
        clearTimeout(this.reconnectTimer);
        this.reconnectTimer = setTimeout(() => {
            if (!this.sock && !this.ended)
                this.fail('The server did not connect to the debugger again within 120 s; see the OpenDream output.');
        }, 120000);
        this.timers.push(this.reconnectTimer);
    }

    /** The new server after a reboot: the same initialize, launch, breakpoints and configurationDone */
    replaySetup() {
        clearTimeout(this.reconnectTimer);
        this.replaying = true;
        const send = (req, args) => {
            if (!req)
                return;
            const seq = this.replaySeq++;
            this.replayed.add(seq);
            this.toServer({ seq, type: 'request', command: req.command, arguments: args || req.arguments });
        };
        send(this.initializeRequest);
        // No stop on entry again: BYOND's reboot does not pause
        if (this.setup.launch)
            send(this.setup.launch, Object.assign({}, this.setup.launch.arguments, { stopOnEntry: false }));
        for (const req of this.setup.breakpoints.values())
            send(req);
        send(this.setup.functionBreakpoints);
        send(this.setup.exceptions);
        send(this.setup.done);
        this.log(`[session] world.Reboot(): the new server connected (connection ${this.connects}); setup sent again`);
        this.output('The world rebooted: the debugger is connected to the new world.', 'console');
    }

    spawnServer(debugPort) {
        const exe = this.cfg.serverExe;
        const args = this.serverArgs(debugPort);
        this.log(`> ${exe} ${args.join(' ')}`);
        this.server = start(exe, args, { cwd: this.cfg.cwd, hidden: true }, line => {
            this.log(`[server] ${line}`);
            // Without the debugger there is no ready event: the world is up at this line
            if (!debugPort && /Server Version .* -> Ready/.test(line))
                this.startClients(this.cfg.serverPort);
        });
        this.guard.add(this.server.pid);
        this.server.on('error', e => this.fail(`Cannot start the server: ${e.message}`));
        this.server.on('exit', code => {
            this.guard.remove(this.server.pid);
            this.log(`[server] exited with code ${code}`);
            if (!this.stopping && !this.ended)
                this.output(`OpenDream server exited (code ${code}).`, 'important');
            this.stop('server exited');
        });
    }

    startClients(port) {
        if (this.clientsStarted || this.ended || !this.cfg.clientExe)
            return;
        this.clientsStarted = true;
        for (let i = 0; i < (this.cfg.clients || 0); i++) {
            const args = ['--connect', '--connect-address', `udp://127.0.0.1:${port || this.cfg.serverPort}`];
            if (this.cfg.clients > 1)
                args.push('--username', `Player${i + 1}`);
            for (const c of this.cfg.clientCvars || [])
                args.push('--cvar', c);
            this.log(`> ${this.cfg.clientExe} ${args.join(' ')}`);
            const client = start(this.cfg.clientExe, args, { cwd: path.dirname(this.cfg.clientExe) },
                line => this.log(`[client${i + 1}] ${line}`));
            this.guard.add(client.pid);
            this.clients.push(client);
            client.on('exit', code => {
                this.guard.remove(client.pid);
                this.log(`[client${i + 1}] exited with code ${code}`);
                client.exited = true;
                if (this.cfg.endWhenClientsClose && !this.ended && this.clients.every(c => c.exited))
                    this.stopFromHere('the game window was closed');
            });
        }
    }

    /** End the session from our side: VS Code is told, then everything stops */
    stopFromHere(why) {
        if (this.sock && !this.stopping) {
            this.stopping = true;
            this.toServer({ seq: 0, type: 'request', command: 'disconnect', arguments: { terminateDebuggee: true } });
            this.timers.push(setTimeout(() => this.stop(why), 3000));
        } else {
            this.stop(why);
        }
    }

    fail(text) {
        this.output(text, 'important');
        this.stop(text);
    }

    /** Kill every process this session started and end the session. Safe to call more than once. */
    stop(why, sync) {
        if (this.ended)
            return;
        this.ended = true;
        for (const t of this.timers)
            clearTimeout(t);
        this.log(`[session] ending: ${why}`);
        for (const c of this.clients)
            killTree(c.pid, sync);
        if (this.server)
            killTree(this.server.pid, sync);
        if (this.sock)
            this.sock.destroy();
        if (this.listener)
            this.listener.close();
        this.guard.stop(sync);
        this.event('terminated');
        this.event('exited', { exitCode: 0 });
    }

    pids() {
        return [this.server && this.server.pid, ...this.clients.map(c => c.pid)].filter(Boolean);
    }

    dispose(sync) {
        this.stop('disposed', sync);
    }
}

module.exports = { OdSession };
