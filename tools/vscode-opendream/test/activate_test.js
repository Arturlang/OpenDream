'use strict';
// Loads extension.js with a stub 'vscode' module: activate() registers everything package.json promises,
// F5 with no launch.json resolves, and the task provider gives a compile task with the DMCompiler matcher.
//   node test/activate_test.js <OpenDream folder> <game folder with a .dme>
const Module = require('module');
const path = require('path');
const pkg = require('../package.json');

const [odRoot, gameDir] = process.argv.slice(2);
const registered = { commands: [], debugTypes: [], taskTypes: [] };
const conf = {
    path: odRoot, dme: '', compilerArgs: ['--suppress-unimplemented', '--define', 'CBT'], serverPort: 25566,
    startClient: true, clientCount: 1, serverCvars: [], clientCvars: [], breakOnRuntime: false, endWhenClientsClose: true,
};
const disposable = { dispose() {} };
class Task { constructor(definition, scope, name, source, execution, matcher) { Object.assign(this, { definition, scope, name, source, execution, matcher }); } }
const vscode = {
    workspace: { workspaceFolders: [{ uri: { fsPath: gameDir } }], getConfiguration: () => ({ get: k => conf[k] }) },
    window: {
        createOutputChannel: () => ({ appendLine() {}, dispose() {} }),
        createStatusBarItem: () => ({ show() {}, dispose() {} }),
        showErrorMessage: m => { throw new Error('error shown: ' + m); },
    },
    debug: {
        registerDebugConfigurationProvider: (t, p) => { registered.debugTypes.push(t); registered.provider = registered.provider || p; return disposable; },
        registerDebugAdapterDescriptorFactory: (t, f) => { registered.factory = f; return disposable; },
    },
    tasks: { registerTaskProvider: (t, p) => { registered.taskTypes.push(t); registered.tasks = p; return disposable; } },
    commands: { registerCommand: c => { registered.commands.push(c); return disposable; } },
    Task, ProcessExecution: class { constructor(exe, args, opts) { Object.assign(this, { exe, args, opts }); } },
    TaskScope: { Workspace: 2 }, TaskGroup: { Build: 'build' }, TaskRevealKind: { Silent: 2 },
    StatusBarAlignment: { Left: 1 }, DebugConfigurationProviderTriggerKind: { Dynamic: 2 },
    EventEmitter: class { constructor() { this.event = () => disposable; } fire() {} dispose() {} },
    DebugAdapterInlineImplementation: class { constructor(a) { this.adapter = a; } },
};
const load = Module._load;
Module._load = function (name, ...rest) { return name === 'vscode' ? vscode : load.call(this, name, ...rest); };

let failed = 0;
const check = (name, ok, detail) => { failed += !ok; console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${detail ? ' (' + detail + ')' : ''}`); };

const ext = require('../extension.js');
ext.activate({ subscriptions: [] });
const wanted = pkg.contributes.commands.map(c => c.command).sort();
check('commands of package.json registered', JSON.stringify(registered.commands.sort()) === JSON.stringify(wanted), registered.commands.join(','));
check('debug type registered', registered.debugTypes.includes('opendream-od') && !!registered.factory);
const cfg = registered.provider.resolveDebugConfiguration(undefined, {});
check('F5 with no launch.json resolves', cfg.type === 'opendream-od' && cfg.request === 'launch' && cfg.__folder === gameDir);
const tasks = registered.tasks.provideTasks();
const compile = tasks.find(t => t.definition.action === 'compile');
check('compile task', compile && compile.matcher === '$opendream-dmcompiler' && compile.execution.exe.endsWith('DMCompiler.exe')
    && compile.execution.args.slice(0, 3).join(' ') === '--suppress-unimplemented --define CBT', compile && compile.execution.args.join(' '));
const engine = tasks.find(t => t.definition.action === 'build-engine');
check('engine build task without node reuse', !engine || (engine.execution.opts.env.MSBUILDDISABLENODEREUSE === '1'
    && engine.execution.args.includes('-p:UseSharedCompilation=false')));
const desc = registered.factory.createDebugAdapterDescriptor({ configuration: cfg });
check('inline adapter made', desc.adapter && typeof desc.adapter.handleMessage === 'function');
desc.adapter.dispose();
ext.deactivate();
console.log(failed ? `${failed} failed` : 'all ok');
process.exit(failed ? 1 : 0);
