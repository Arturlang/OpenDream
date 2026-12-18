# OpenDream Launch and Debug (VS Code)

F5 for a DM game on OpenDream: compile the .dme with DMCompiler (errors in the Problems panel), start
`OpenDreamServer` with the debugger and an `OpenDreamClient` connected to it, and debug DM code. Shift+F5
stops the server, the clients and anything else the session started.

It sits beside the **DreamMaker Language Client** (`platymuus.dm-langclient`): that one keeps the language
features of `.dm` files and its BYOND debugger (type `byond`). This one adds only build, launch and debug for
OpenDream, with its own debug type `opendream-od`, settings `opendreamDebug.*` and commands `OpenDream: ...`.
No code is copied from the DreamMaker extension (GPL-3.0); this one is MIT, as OpenDream.

## Install

    python -I tools/vscode-opendream/pack.py          # makes opendream-od-debug-<version>.vsix here

Then in VS Code: Extensions view, `...` menu, **Install from VSIX...**, pick the file (or
`code --install-extension <file>`; for Insiders `code-insiders`). Nothing to build: plain JavaScript, no
dependencies.

## Set up a game folder

1. Build OpenDream (`dotnet build OpenDream.slnx -c Release`) or use a release folder.
2. Copy `templates/launch.json` to `<game>/.vscode/launch.json` (for /tg/: `templates/tg/launch.json`).
3. Put the settings of `templates/settings.json` (or `templates/tg/settings.json`) into `<game>/.vscode/settings.json`
   and set `opendreamDebug.path` to the OpenDream folder.
4. Optional: `templates/tasks.json` for Ctrl+Shift+B (compile only).

F5 with no launch.json also works: it uses the settings and the first .dme in the folder.

## Settings

| Setting | Default | |
|---|---|---|
| `opendreamDebug.path` | | OpenDream build (`bin/Content.Server`, `bin/Content.Client`, `bin/DMCompiler`) or release folder (`server/`, `client/`) |
| `opendreamDebug.dme` | first .dme | relative to the workspace folder |
| `opendreamDebug.compilerArgs` | `--suppress-unimplemented --define CBT` | DMCompiler arguments before the .dme |
| `opendreamDebug.serverPort` | 25566 | game port, server bound to 127.0.0.1 |
| `opendreamDebug.startClient`, `clientCount` | true, 1 | clients start once the world is up; 2+ get names Player1.. |
| `opendreamDebug.serverCvars`, `clientCvars` | | `name=value` each |
| `opendreamDebug.breakOnRuntime` | false | first state of the **Runtime errors** box in the Breakpoints view |
| `opendreamDebug.endWhenClientsClose` | true | closing the last game window ends the session |

Launch configuration fields: `dme`, `compile` (false: skip the compile), `openDreamPath`, `stopOnEntry`,
`clients`, `serverCvars`, `clientCvars`.

## How F5 behaves

1. Compile: a VS Code task runs DMCompiler. A failed compile stops the launch; errors and warnings are in
   the Problems panel. Terminate the task (trash icon) to cancel a compile.
2. The server starts with `opendream.debug_adapter_launched=<port>` and connects back to the extension; the
   world starts after the breakpoints are sent, so breakpoints in `world/New()` hit.
3. The client starts when the world is up. The **OpenDream** output channel has the server and client logs;
   `world.log` and runtimes show in the Debug Console.
4. Stop (Shift+F5), the server exiting or crashing, the last client window closing, or VS Code closing: every
   process of the session is killed by PID with its child tree (`taskkill /T`). If VS Code itself is killed, a
   small watchdog (a hidden PowerShell started with the session) kills them; the server also shuts down by
   itself when the debugger connection drops.

Ctrl+F5 (or **OpenDream: Run Without Debugging**, or the `OD run` button in the status bar) runs the same
without the debug adapter. **OpenDream: Compile** (`OD compile`) compiles only. **OpenDream: Build OpenDream**
runs `dotnet build` of the checkout with `MSBUILDDISABLENODEREUSE=1` and `-p:UseSharedCompilation=false`, so no
MSBuild node or compiler server stays behind. F5 never builds C#.

## Debugger

| Feature | |
|---|---|
| Line breakpoints | set before start and while running; a line with no code moves to the next line with code |
| Conditions, hit counts, log points | condition: a path or one comparison (see Evaluate); hit count `5`, `>= 5`, `== 5`, `% 5`; log point `{expr}` |
| Function breakpoints | `/proc/name`, `/datum/type/proc/name` |
| Runtime errors | the **Runtime errors** box (off by default): stops at the runtime with the DM stack; the message in the exception widget; continue ends the proc as without a debugger |
| Step over / into / out | by line; by instruction in the Disassembly view |
| Pause | stops at the next DM instruction, also in a busy loop; between ticks with no DM running it shows a thread with no frames |
| Call stack, variables | arguments (with `src`, `usr`), locals, globals (lazy), objects and lists expand |
| Evaluate (watch, hover, console) | no DM code runs: names (locals, args, `src`, `usr`, `world`, `global.x`, src vars, globals), `.var`, `[index]`, `["key"]`, number and string literals, one `== != < > <= >=`, a leading `!` |
| Not supported | setting variables, calling procs from the console, data breakpoints |

A stop holds only the game thread. The network, the PVS workers and the debugger's own reader keep going:
clients stay connected (checked with a 5 minute stop) and their windows work, but the world does not move.
After continue the server does not catch up: world.time moves one tick, sleeps resume as if no time passed.
A breakpoint in DM code that runs off the game thread (a Byondapi call from another thread) does not stop.

Cost: the server checks one flag before each DM instruction (about 2-4 % on a tight arithmetic DM loop in a
Release build, also without a debugger); attaching the debugger with no breakpoints adds nothing measurable.
A breakpoint costs only when hit (its opcode is patched into the proc).

## Tests

- `tools/odharness/regress/cases/od_debugger` (regress, OD only): the adapter in the server, through DAP.
- `node test/session_test.js <OpenDream folder> <scratch dir>`: this extension's adapter and process handling
  with the real server and client, without VS Code: breakpoint through the extension, Stop, server crash,
  Ctrl+F5, closing the client, and the extension host killed. Each checks every PID is gone.
