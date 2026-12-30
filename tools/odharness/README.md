# OpenDream vs BYOND self-test harness

Everything runs from this folder with `python -I odh.py <command>`; `python -I odh.py --help` lists all
commands. State (PIDs, logs) lives in `state.json`, output (logs, screenshots, traces) in `out/`.
Both are git-ignored.

Client config: every OD client the harness starts as a test (scene clients, a client with the test probe cvar,
perf load clients, parity live clients) gets engine env `ROBUST_CONFIG_FILE` = a new, empty
`out/client_config_test_s<slot>_<log>.toml`, so it runs at the defaults and never reads or writes the user's
`client_config.toml`. A case that sets `ROBUST_CONFIG_FILE` itself (odmenu, perfdisplay) keeps its own file. The
user's own session (`play.cmd`, `odh.py play` / `od-client` with no `opendream.test_probe_dir` cvar) keeps the
user's config. `harness_check.py userconfig` checks it.

## Setup

- Windows, Python 3, PowerShell 7 (`pwsh`), BYOND installed (`BYOND_BIN` overrides
  `C:\Program Files (x86)\BYOND\bin`). `OD_ROOT` overrides the OpenDream checkout (default: this repo).
- `trace`: `dotnet tool install -g dotnet-trace` (also handy: `dotnet-counters`, `dotnet-dump`).
- `tracysum.py`: build Tracy 0.13.1's `csvexport` into `tracy-0.13.1/` here (git-ignored).
- `alloctop/`: allocation summary from a `.nettrace`; `dotnet run --project alloctop -- <trace>`.

## Layout

| Path | What |
|---|---|
| `odh.py` | the harness CLI |
| `win32.ps1`, `threads.ps1` | window placement, screenshots, guarded input, per-thread CPU |
| `mkdmi.py`, `dmiview.py` | make solid-colour DMIs, dump a DMI's states |
| `speedscope.py`, `tracysum.py`, `alloctop/` | summarise dotnet-trace, Tracy and allocation captures |
| `scenes/<name>/` | minimal repro projects for both engines |
| `parity/` | builtin parity suite against saved BYOND results (see its README) |
| `perf/` | quick speed and memory comparison: micro cases and a TGMC boot (see its README) |
| `regress/` | one small world per bug found in a real game, OD output compared with BYOND (see its README) |
| `smoke/` | TGMC's unit tests plus our TGMC checks, headless on both engines (see its README) |
| `tground/` | a /tg/station round on OD: a player readies through the lobby's procs, the round starts, the MC is watched 60 s (see its README) |
| `gate.py` | build what changed, run the checks, compare failing cases with the committed known failures (gate_known.json); bisect |
| `scripts/` | one-off loops kept for reference (helmet capture, soak, jump tracking) |

## Time rules

For every harness run, by a person or an agent (agent briefs point here):

- **Cap: 30 minutes of wall time per run.** Every runner (client.py, regress.py, gate.py, harness_check.py, smoke,
  parity run/render, perf, tour, tground, tgdrift, tgboard) starts `runcap.py`. At the cap a watchdog thread kills
  the processes this run started (never by name), prints the case that was running, the cases done with PASS/FAIL, the cases not run, and exits **124**
  with a last line `CAPPED after 30 min`. A hung case is cut too. Each case start prints
  `[cap] <runner>: <case> starts, N min gone, M min left`. A runner started by another (gate, shards) keeps to the
  parent's deadline less 20 s (env ODH_CAP_DEADLINE).
- **A stopped run leaves nothing.** Each runner puts itself in a Windows job (`procjob.py`) with every process it starts,
  detached clients, servers and browser helpers too. Killing the runner, or the shell it runs in, ends them all. Only a
  run with `--keep` leaves its game running, and only after a normal end. `harness_check.py killrun` checks it.
- `ODH_MAX_MINUTES=N` lowers the cap (fractions allowed). A value above 30 is refused unless
  `ODH_MAX_MINUTES_FORCE=1` is set too, and then the run prints a warning. **That override is for a run the user has
  agreed to; agents never set it.** A run that cannot fit in 30 minutes by shards or parts is reported to the main
  session, with its reason and its real need in minutes; the main session asks the user.
- Long suites are split, not raised: `client.py --shards auto` (below), `tgboard.py --budget MIN` and `--resume`
  (tground/README.md). The gate runs the client check sharded.
- Start long runs in the background and wait for the completion notice. No polling loops, no sleeps to wait for a
  run; work on the next thing meanwhile.
- A slow shared tool is made faster, not waited on: look at the slowest cases (`client.py` prints seconds per case;
  out/client_case_times.json) and turn fixed sleeps into waits on a condition where the check stays the same.

## Safe starts

The harness checks before each start; scripts around it need no checks of their own (`safestart.py`, `roundlock.py`).

- **Memory.** A server or client start waits until 3 GB is free, the server of a real game round until 9 GB
  (`safestart.FLOOR_GB`). After 10 minutes (`ODH_MEM_WAIT_S`) it stops with `NOT STARTED: ...`.
- **Round lock.** One real round (a compiled json over 15 MB) or sharded suite runs on the PC at a time. `od-server` and
  `client.py --shards` take the lock themselves, wait up to 30 minutes for it (`ODH_LOCK_WAIT_S`), and free it at the
  end, after the game is stopped. It is stale only when the process that took it and its game server are both gone.
- Waiters queue: the one that has waited longest gets the lock next, and one whose process is gone loses its place. Give
  `take` a WAIT_S; a loop of short takes never gets a place.
- By hand: `python -I roundlock.py show | take NAME [WAIT_S] | free NAME`. A run in the same script as the `take` counts
  as the same owner; in another shell, set `ODH_ROUND_LOCK=NAME`. A lock taken by hand has no end of its own: free it.
- A person at a terminal (play.cmd) is told about low memory and never held up.

## Client suite in shards

    python -I regress/client.py --shards auto [--slots 6,7,8] [case ...]

The full suite (about 29 min on 3 shards) is for a release and after big merges. For a change, run the cases it can
break: `client.py --changed` (regress/README.md, "Choosing cases"); it works with `--shards` too.

`--shards N|auto` (regress/shards.py): N harness slots run the suite at once, each a server and a client (1-1.5 GB
with scene cases). `auto` takes 4 shards with 8 GB free, else 1 shard per 1.5 GB free over 1.5 GB, at most 3. Slots:
`--slots` or env `ODH_SHARD_SLOTS`, else this slot and slot+50, slot+100, slot+150. The first shard runs in this tree; each other shard runs from
its own copy of the harness, out/shards/s<slot>/ (files copied again where this tree's file is newer; a json
compiled in the copy is kept), with OD_ROOT at this build, so scene folders, compiled jsons, logs and state are never
shared. Shared on purpose: RscCache (never emptied; the mobswap cases, which write and delete their own 16 files,
stay in one shard: client.SHARD_GROUPS), golden files (read only), the binaries.

The shards take their next case from one queue, the longest first, so they end together (case times:
out/client_case_times.json, updated by every run; seed regress/case_times.json). Then, on a quiet PC, one at a time:

1. the cases in `client.QUIET`: limits too close to what a loaded PC gives, and cases that load every core themselves;
2. each case that failed beside the other shards, once more. If it passes now it is counted as `pass alone only`. For a
   case in `client.TIMED` (a limit on time or frames) that is a pass; for any other case the run still exits with 1,
   because the cause is not known.

Each shard's full output: out/shards/run_s<slot>.txt, run_quiet.txt, run_alone.txt. The merged report ends with a line in
which every case has one count, and the usual line:

    331 cases: 327 pass, 2 pass alone only (animloop slowball), 1 fail (visxy), 1 cut off (walkhitch)
    329/331 pass (1200s)

`probe: slow reply to X: N s` in a case's output: the client answered, but later than the probe's own timeout. The probe
waits up to 45 s as long as the client's process runs. A shard that hits the cap gives exit 124.
`client started again`: Windows gave the client's window no OpenGL context and the client ended at its start; the harness
starts it once more. `client replaced`: the client drew nothing after Windows took a monitor away (switched off, asleep).
Both are printed as they happen, and so is each change of the monitors.

## Gate

Run after every change, before a commit:

    python -I gate.py                       # regress, client, smoke, parity; about 4 min, cached parts 0 s
    python -I gate.py --checks regress,parity:geometry    # only what the change can break
    python -I gate.py --all                 # adds render (needs the client)
    python -I gate.py --checks tground      # opt-in only (not in the default set or --all): /tg/ round start
                                            # with a readied player, MC health; 5-8 min (tground/README.md)
    python -I gate.py --accept              # the current failures go into gate_known.json (commit it)

Each check runs again only when its inputs changed (built binaries by content hash, its own tool files, TGMC code
for smoke). A project is built when a file of its source roots is newer than its output and than at its last
build (out/gate/builds.json); the compiler's roots are DMCompiler and Robust.Shared.Maths (its only reference),
not OpenDreamShared.

Compiled jsons (odh.py play and scene, client.py, regress, smoke, perf) are compiled again only when their
fingerprint (`<x>.json.fp`, fingerprint.py) differs: a content hash of the compiler build (DMCompiler assemblies
and DMStandard), the compiler arguments (defines), and the .dme with its #include tree (size, mtime, content hash
per file; a file with a new mtime is read, and the same content is no change). So a C# build of other projects,
a rebuild that gives the same compiler, a touch or a branch switch with the same DM files compiles nothing. A json
with no fingerprint (the first run after this change) or from another compiler build is compiled again. Not an
input: resource files (.dmi, .ogg); a file added for a path the last compile could not find needs `play
--recompile` (or delete the json).

Each check's line gives its seconds; the gate as a whole keeps to the 30 min cap (Time rules). Typical: regress
1-6 min, smoke 1.5-4 min, parity 2 min, tground 5-8 min, the client check sharded about 21 min (one slot alone
38-41 min). When the client check and headless checks (regress, smoke, parity) both have to run, the client check
runs beside them (`--shards auto` with 2 GB kept for them, ODH_SHARD_RESERVE_GB) and its quiet phase waits until
they are done (ODH_SERIAL_HOLD), so the timed cases still run on a quiet PC.

The result is the list of failing cases by name: `+` newly failing, `-` fixed. A count that stays the same can
hide one fix and one new break, so the gate never compares counts. Exit 1 on any new failure.
A failing case is "known" (ok) only when it is in `gate_known.json` (committed, one list for all worktrees: names
have no worktree path). A check with no entry there has no known failures. Until 2026-12-10 the gate compared with
an uncommitted out/gate/baseline.json, and with none it took every failing case as known (od_dock failed under
"gate: ok"; harness_check gateknown).
A runner that exits with an error, crashes, leaves no result or runs 0 cases is a FAIL with a `!` line that gives
the reason, known or not; it is never written into gate_known.json (HARNESS-9).
State files (odh.py, parity/procs.py, gate) are written atomically; an empty or bad one is read as empty with a
warning.

To find the commit that broke a case:

    python -I gate.py bisect <good-commit> --checks smoke --case od_walk_occupied

It copies the harness out of the tree, then runs `git bisect run` with a build and the checks per commit
(a commit that does not build is skipped). The tree must have no uncommitted changes to tracked files.

## Typical loops

Full game, side by side:

    python -I odh.py od-server E:\GithubRepos\TerraGov-Marine-Corps --json tgmc.json
    python -I odh.py od-client E:\GithubRepos\TerraGov-Marine-Corps [--skin-dump] [--cvar k=v]
    python -I odh.py by-server E:\GithubRepos\TerraGov-Marine-Corps tgmc.dmb
    python -I odh.py by-client
    python -I odh.py place both 1600 900        # identical outer window size
    python -I odh.py shot lobby                 # out/lobby.png = OD left, BYOND right
    python -I odh.py click od 112 428           # client-area coords
    python -I odh.py perf 30                    # CPU/RAM of all four, OD FPS, server tick metrics
    python -I odh.py trace od-client 20         # dotnet-trace + game-thread hot path

Minimal repro scene (the fastest way to settle "is it OD or the game?"):

    python -I odh.py scene parallax 900 700 [-D DEFINE] [--cvar k=v] [--server-cvar k=v] [--od-only]

`--cvar` goes to the client, `--server-cvar` to the OD server (e.g. `net.fakelagmin=0.05`, `net.fakeloss=0.01`:
the server delays or drops its own packets, a link with latency for the client).

BYOND only (no OpenDream build), and a short animated capture of a running scene:

    python -I odh.py scene fog 900 720 --by-only [-D TILE_STATIC]
    python -I odh.py burst fog_motion 30 150 by --scene      # out/scene_fog_motion.gif

`scenes/fog` is the TGMC camera-fog prototype (soft reveal disks masked by server LOS markers; see its scene.dme).

`--by-port N --dme FILE` runs a BYOND-only side copy with its own state keys, so an open scene keeps running
(`stop scene-side` ends side copies). `shot`/`film ... --scene --by-port N` act on that side copy.

OD servers started by the harness listen on 127.0.0.1 only (no Windows Firewall prompt per exe path);
`ODH_PUBLIC=1` in the environment lets other machines connect.

A second player: `odh.py od-client <game> --second --username Player2 [--no-wait] [--scene] [--address IP]
--cvar opendream.test_probe_dir=odprobeB_<slot>` (state `od_client2`, `out/od_client2.log`; `--scene` joins the
scene server; another address than 127.0.0.1 needs the server started with `ODH_PUBLIC=1`). It gets the next free
CEF cache and browse() file folder.

A player's client: `odh.py od-client <game> --plain` (or `play ... --plain`) starts the client as play.bat does,
with no cvar at all (no probe, no `debug_renderperf`; `--cvar` is dropped) and does not wait for a frame. `shot`
and `film` still capture it. Use it to check that a bug is not hidden by the test cvars.

`ODH_SLOT=N` (1, 2, ...) in the environment runs a second harness beside this one (another worktree of the
repository): its own ports (+40 a slot) and client data folders. Each slot has its own state file (slot 0
`state.json`, slot N `state.slotN.json`; also `parity/state.slotN.json`, `out/scene_spare.slotN.json`), so
`stop` on one slot never stops a process of another slot in the same checkout (HARNESS-8). `stop all` stops this
slot's game, scenes (a `--reuse` client too) and prestarted scene server; `stop game` only od and by.
`ODH_STATE_DIR` moves the state files (tests only). Logs in `out/` are still shared by the slots of one checkout.
Windows reserves port ranges, and they can change on each start (`netsh int ipv4 show excludedportrange protocol=tcp`,
and `udp`). If one covers a slot's ports, the slot moves them 14000 or 7000 down and prints a `ports:` line (`ports.py`).
`ODH_BY_PORT` sets the BYOND port of regress.py and parity runs by hand.

Scenes live in `scenes/<name>/scene.dme`, are compiled by both compilers, run on their own ports
(OD 26410, BYOND 26010) so a game can stay up, and land in `out/scene_<name>[_DEFINES].png`.
Add `--scene` to shot/click/perf/windows to act on the scene engines. `mkdmi.py` makes solid-colour
DMIs so scenes need no game assets.

`python -I version_check.py` checks the version a build has when it comes from git tags, a source archive or the
`VERSION` file. It uses its own small repository and takes 5 s. The client case `buildversion` checks where the version is
shown and the message for a client with a different build.

`python -I acz_check.py` (ODH_SLOT): made icons in the resource package (ACZ). A made icon's PNG is made when
first needed; this starts scenes/lazyacz with the status host on, reads /manifest.txt and checks the hash of each
made icon's file (about 1.5 s). Only a server with a Content.Client.zip beside it (a release: "hybrid ACZ") puts
runtime files in the package; on a development build it prints SKIP. Run it with OD_ROOT=<copy of the build with
any Content.Client.zip in bin/Content.Server>.

Each OD server the harness starts gets a guard process (`odh.py logguard`): when the server's log passes
`ODH_LOG_CAP_MB` (default 1024; 0 turns the guard off) it stops the server and writes a last line in the log.
`python -I harness_check.py [capcut] [killrun] [roundlock] [memfloor] [suitecount] [failed_play] [logcap] [slots] [badjson] [oldjson] [zerostate] [gatecrash] [noserver] [blackshot] [lockedshot] [storedzoom] [sceneimports] [gamedefines] [ports]`
(ODH_SLOT, about 9 s) checks the harness itself (zerostate, gatecrash, noserver: HARNESS-9, see the docstring);
capcut (about 13 s): client.py with a 5 s cap and a case hung in a child is cut with exit 124 and the cap report, the
child is dead; a cap of 45 with no force is refused; a parent's deadline holds. A failed
`play` start stops its server (HARNESS-2); the guard stops scenes/logflood at 4 MB (HARNESS-6); `stop all` on
one slot stops its scene client and not another slot's server (HARNESS-8, no game needed). badjson checks the
server: a missing, empty or bad `opendream.json_path` gives one fatal line and exit code 1, no NRE (MISC-44). oldjson: a json from
another DMCompiler (opcode hash changed, or a native proc of this runtime missing) gives one fatal line that says
to compile again, and exit code 1 (LOG-3). blackshot (HARNESS-11/12, about 15 s, a client): a black frame from the
client gives a black file and a `shot:` line (never hidden); with `--os`, an all-black PrintWindow shot is taken again
after 2 drawn frames (skipped while the screen is locked), then filled from the client's own frame (probe framedump).
lockedshot (HARNESS-12, about 13 s): OD `shot` and `film` make no OS capture, and the file has the window's size with
the client area at its OS place; it passes with the screen locked.
storedzoom (read only): no `cef_cache/<N>` profile keeps a per-host page zoom. sceneimports: scene helper modules
of one name (scenes/*/measure.py) load apart; cases load them with client.py `scene_module(scene, name)`.

## Tests in the background (screen locked, no focus)

Every case of the default client suite, the gate and harness_check runs with the user's screen locked and with no
focus, front or visible window (HARNESS-12):

- Pictures: `shot`, `film` and `burst` of an OD client with a test probe take the client's own drawn frames (probe
  `winshot` / `winfilm`: the window's final image read back from the GPU, maps, UI, browser pages; a popup OS window
  with `--title` too), put in the window's OS frame (`clientshot.py`: same file size and client-area place as an OS
  capture; title bar rows (32,32,32), other frame pixels black). Every scene client gets a probe (`odshot`) when the
  case gives none; parity live clients get `odlive`. An OS capture is black while the screen is locked. `--os` or
  `ODH_CAPTURE=os` takes PrintWindow; BYOND is always captured by the OS. A `--plain` client (no probe) is captured
  by the OS, with a `shot:` line that says so. Cost: about 0.34 s a shot (odh process start included), PrintWindow
  about 0.6 s (pwsh start); a 4.5 s film 5.7 s in all (PrintWindow 5.4 s).
- Input: OD cases send keys, clicks and focus through the probe (`mouse`, `press`, `keys`, `keydown`, `window_focus`,
  the prompt hook), never OS events.

Exceptions: these need a real front window, OS input or the OS screen, so they are opt-in, never in the default
suite or the gate:

| What | Why |
|---|---|
| `client.py <case> --golden` for cmdbar, menukeys, inputkeys, easing and other BYOND recordings | DreamSeeker gets real keys and clicks (SendKeys, keybd_event, mouse_event need it in front) and is filmed by PrintWindow |
| `gate.py --checks render` (`--all`) | parity/render.py shows each page in DreamSeeker too and captures it by the OS |
| `tour/tour.py` | BYOND's right-click menus are native menus: real right click, cursor moves, screen grab of the menu |
| `odh.py click / key / hold / seq / cursor / menus`, `shot --os` | hand tools for real OS input and OS pictures |

## Things that bite

- **The recorded OD server pid is a host** (since world.Reboot() support): OpenDreamServer.exe runs the server as its
  child, a new one at each reboot. Sample CPU, memory, dotnet-trace or dumps on `odh.server_pid(pid)`, never on the
  recorded pid (17 MB, no CPU). `odh.kill` stops a process and its children and waits for each: a big server's
  child ends seconds after its host and keeps the bin dlls locked until then. `harness_check.py hostchild` checks it.
- **Clicks are real mouse input** (SDL ignores posted button messages). `click` hit-tests the target
  pixel first and refuses if another app's window covers it, so it can never click into something else.
- Popups: `windows by` lists them; `--title "<empty>"` targets BYOND's untitled tgui popups.
- A client-only reconnect to a running OD server leaves a half-initialised session; restart both.
- Git Bash rewrites `/paths` in arguments; launching through this script avoids that.
- GPU-bound numbers are meaningless while another game is using the GPU or covering the window
  (occluded windows are throttled). CPU numbers are still fine.
- `skin` reads the OD skin dump (`od-client --skin-dump`); `tree by` gives BYOND's real control
  geometry, since DreamSeeker controls are Win32 child windows.
