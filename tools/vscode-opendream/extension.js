'use strict';
// OpenDream Launch and Debug: build, launch and debug only. Language features stay with the DreamMaker
// Language Client; this extension uses its own debug type (opendream-od), settings and commands.
const vscode = require('vscode');
const path = require('path');
const paths = require('./lib/paths');
const { OdSession } = require('./lib/session');

const TYPE = 'opendream-od';
const sessions = new Set();
let output;

function settings() {
    return vscode.workspace.getConfiguration('opendreamDebug');
}

function folderOf(config) {
    const folders = vscode.workspace.workspaceFolders || [];
    return (config && config.__folder) || (folders[0] && folders[0].uri.fsPath);
}

function binaries(config) {
    return paths.resolve((config && config.openDreamPath) || settings().get('path'));
}

function dmeOf(folder, config) {
    return paths.findDme(folder, (config && config.dme) || settings().get('dme'));
}

function compileTask(folder, dme, bins) {
    const args = [...settings().get('compilerArgs'), dme];
    const task = new vscode.Task({ type: TYPE, action: 'compile', dme: path.relative(folder, dme) },
        vscode.TaskScope.Workspace, 'compile', TYPE,
        new vscode.ProcessExecution(bins.compiler, args, { cwd: path.dirname(dme) }), '$opendream-dmcompiler');
    task.group = vscode.TaskGroup.Build;
    task.presentationOptions = { reveal: vscode.TaskRevealKind.Silent, clear: true };
    return task;
}

function buildEngineTask(bins) {
    // No reused MSBuild nodes or compiler servers stay behind after the build
    const env = { MSBUILDDISABLENODEREUSE: '1', DOTNET_CLI_TELEMETRY_OPTOUT: '1' };
    const args = ['build', 'OpenDream.slnx', '-c', 'Release', '-p:UseSharedCompilation=false', '-p:NuGetAudit=false', '-v', 'q'];
    const task = new vscode.Task({ type: TYPE, action: 'build-engine' }, vscode.TaskScope.Workspace, 'build OpenDream', TYPE,
        new vscode.ProcessExecution('dotnet', args, { cwd: bins.source, env }), '$msCompile');
    task.group = vscode.TaskGroup.Build;
    return task;
}

/** Run a task and wait for its exit code */
async function runTask(task) {
    const execution = await vscode.tasks.executeTask(task);
    return new Promise(resolve => {
        const done = vscode.tasks.onDidEndTaskProcess(e => {
            if (e.execution === execution) {
                done.dispose();
                ended.dispose();
                resolve(e.exitCode);
            }
        });
        // A task the user terminates may end with no process exit code
        const ended = vscode.tasks.onDidEndTask(e => {
            if (e.execution === execution) {
                setTimeout(() => { done.dispose(); ended.dispose(); resolve(undefined); }, 500);
            }
        });
    });
}

async function compile(folder, config) {
    const bins = binaries(config);
    if (!bins.compiler)
        throw new Error('DMCompiler was not found next to the server.');
    const dme = dmeOf(folder, config);
    const code = await runTask(compileTask(folder, dme, bins));
    return code === 0;
}

class ConfigProvider {
    provideDebugConfigurations() {
        return [{ type: TYPE, request: 'launch', name: 'OpenDream: compile and run' }];
    }

    resolveDebugConfiguration(folder, config) {
        // F5 with no launch.json
        if (!config.type && !config.request) {
            config.type = TYPE;
            config.request = 'launch';
            config.name = 'OpenDream: compile and run';
        }
        config.__folder = (folder && folder.uri.fsPath) || folderOf(config);
        return config;
    }

    async resolveDebugConfigurationWithSubstitutedVariables(folder, config) {
        const dir = config.__folder;
        try {
            binaries(config);
            dmeOf(dir, config);
        } catch (e) {
            vscode.window.showErrorMessage(`OpenDream: ${e.message}`);
            return undefined;
        }
        if (config.compile !== false) {
            const ok = await compile(dir, config);
            if (!ok) {
                vscode.window.showErrorMessage('OpenDream: compile failed; see the Problems panel.');
                return undefined;
            }
        }
        return config;
    }
}

class AdapterFactory {
    createDebugAdapterDescriptor(session) {
        const config = session.configuration;
        const s = settings();
        const bins = binaries(config);
        const dme = dmeOf(config.__folder, config);
        const startClient = s.get('startClient');
        const clientCount = config.clients !== undefined ? config.clients : s.get('clientCount');
        const cfg = {
            serverExe: bins.server,
            clientExe: bins.client,
            json: paths.jsonOf(dme),
            cwd: path.dirname(dme),
            serverPort: s.get('serverPort'),
            clients: startClient ? clientCount : 0,
            serverCvars: [...s.get('serverCvars'), ...(config.serverCvars || [])],
            clientCvars: [...s.get('clientCvars'), ...(config.clientCvars || [])],
            breakOnRuntime: s.get('breakOnRuntime'),
            endWhenClientsClose: s.get('endWhenClientsClose'),
            noDebug: !!config.noDebug,
            stopOnEntry: !!config.stopOnEntry,
        };
        const emitter = new vscode.EventEmitter();
        const od = new OdSession(cfg, msg => emitter.fire(msg), line => output.appendLine(line));
        sessions.add(od);
        const adapter = {
            onDidSendMessage: emitter.event,
            handleMessage: msg => od.handle(msg),
            dispose: () => {
                od.dispose();
                sessions.delete(od);
                emitter.dispose();
            },
        };
        return new vscode.DebugAdapterInlineImplementation(adapter);
    }
}

class TaskProvider {
    provideTasks() {
        const dir = folderOf();
        const tasks = [];
        try {
            const bins = binaries();
            if (dir && bins.compiler)
                tasks.push(compileTask(dir, dmeOf(dir), bins));
            if (bins.source)
                tasks.push(buildEngineTask(bins));
        } catch { /* no path set yet: no tasks */ }
        return tasks;
    }

    resolveTask(task) {
        const d = task.definition;
        try {
            const bins = binaries();
            if (d.action === 'compile') {
                const dir = folderOf();
                const t = compileTask(dir, dmeOf(dir, { dme: d.dme }), bins);
                return new vscode.Task(d, task.scope || vscode.TaskScope.Workspace, task.name || t.name, TYPE, t.execution, '$opendream-dmcompiler');
            }
            if (d.action === 'build-engine' && bins.source)
                return new vscode.Task(d, task.scope || vscode.TaskScope.Workspace, task.name || 'build OpenDream', TYPE,
                    buildEngineTask(bins).execution, '$msCompile');
        } catch (e) {
            output.appendLine(`[tasks] ${e.message}`);
        }
        return undefined;
    }
}

function startSession(noDebug) {
    const folder = (vscode.workspace.workspaceFolders || [])[0];
    return vscode.debug.startDebugging(folder, { type: TYPE, request: 'launch', name: 'OpenDream', noDebug }, { noDebug });
}

function activate(context) {
    output = vscode.window.createOutputChannel('OpenDream');
    context.subscriptions.push(output);
    context.subscriptions.push(vscode.debug.registerDebugConfigurationProvider(TYPE, new ConfigProvider()));
    context.subscriptions.push(vscode.debug.registerDebugConfigurationProvider(TYPE, new ConfigProvider(),
        vscode.DebugConfigurationProviderTriggerKind.Dynamic));
    context.subscriptions.push(vscode.debug.registerDebugAdapterDescriptorFactory(TYPE, new AdapterFactory()));
    context.subscriptions.push(vscode.tasks.registerTaskProvider(TYPE, new TaskProvider()));

    context.subscriptions.push(vscode.commands.registerCommand('opendreamDebug.compile', async () => {
        try {
            const ok = await compile(folderOf());
            vscode.window.setStatusBarMessage(ok ? 'OpenDream: compiled' : 'OpenDream: compile failed', 5000);
        } catch (e) {
            vscode.window.showErrorMessage(`OpenDream: ${e.message}`);
        }
    }));
    context.subscriptions.push(vscode.commands.registerCommand('opendreamDebug.run', () => startSession(true)));
    context.subscriptions.push(vscode.commands.registerCommand('opendreamDebug.debug', () => startSession(false)));
    context.subscriptions.push(vscode.commands.registerCommand('opendreamDebug.buildEngine', async () => {
        try {
            const bins = binaries();
            if (!bins.source)
                throw new Error('opendreamDebug.path is not an OpenDream source checkout (no OpenDream.slnx).');
            await runTask(buildEngineTask(bins));
        } catch (e) {
            vscode.window.showErrorMessage(`OpenDream: ${e.message}`);
        }
    }));

    for (const [cmd, text, tip] of [
        ['opendreamDebug.compile', '$(gear) OD compile', 'OpenDream: compile the .dme'],
        ['opendreamDebug.run', '$(play) OD run', 'OpenDream: run without debugging (Ctrl+F5)'],
    ]) {
        const item = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left, 0);
        item.text = text;
        item.tooltip = tip;
        item.command = cmd;
        item.show();
        context.subscriptions.push(item);
    }
}

function deactivate() {
    // The editor is closing: kill every tree now, synchronously
    for (const s of sessions)
        s.dispose(true);
    sessions.clear();
}

module.exports = { activate, deactivate };
