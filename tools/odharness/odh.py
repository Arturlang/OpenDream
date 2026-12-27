"""OpenDream vs BYOND self-test harness.

Run with `python -I odh.py <command> ...`. State (PIDs, ports, log paths) lives in state.json
next to this file (ODH_SLOT=N: state.slotN.json), so commands can be issued one at a time from any shell.

  play       <game_dir> [--dme X.dme] [--by] [--no-build] [--recompile] [--cvar k=v] [--server-cvar k=v] [--plain]  build if stale, compile if stale, restart server+client
             (--plain: the client gets no cvar, as a player's: no probe, no renderperf; --cvar is dropped)
  od-server  <game_dir> [--json X.json] [--wait REGEX] [--cvar k=v] [--env K=V]  boot OpenDreamServer (metrics on :44880) and wait
  od-client  <game_dir> [--uncapped] [--skin-dump] [--cvar k=v]...boot OpenDreamClient, wait for first frame
             [--second] [--address IP] [--username NAME] [--no-wait] [--plain]   --second: another player beside the first
             (state od_client2, out/od_client2.log); --address: connect there, not 127.0.0.1 (a LAN address needs
             the server started with ODH_PUBLIC=1); --no-wait: do not wait for a map frame (a lobby with no map)
  by-server  <game_dir> <x.dmb>                        boot DreamDaemon on the BYOND port
  by-client                                            boot DreamSeeker against it
  compile-od <game_dir> <x.dme> [-D DEF ...]           DMCompiler, prints phase timings
  compile-by <game_dir> <x.dme> [-D DEF ...]           BYOND dm.exe with defines
  place      <od|by|both> [W H]                        same outer window size for both clients (default 1600x900)
  shot       <name> [od|by|both] [--os]                window picture; both -> side-by-side <name>.png
  film       <od|by> <ms> <name> [--os]                shots for ms -> out/<name>_<engine>/<ms>.png
             (OD with a test probe: the client's own drawn frames in the window's frame, right with the screen
             locked; --os or ODH_CAPTURE=os: PrintWindow, as BYOND always; HARNESS-12)
  click      <od|by|both> X Y [--right] [--double] [--hover]  click at client-area coords (--hover: move only)
  hold       <od|by|both> <KEY> [ms]                  hold a key with auto-repeat, then release
  key        <od|by|both> KEYS [--no-activate]         SendKeys-syntax keys to the window (--no-activate: to the focused one)
  focus      <od|by>                                   active window and focused control as JSON
  windows    [od|by|both]                              list visible top-level windows (popups included), with hwnd
  close      <od|by> --title hwnd:N                    close one of those windows
  menus      <od|by> [dir]                             open native popup menus as JSON; dir: screen shot of each
  cursor     <od|by> X Y                               move the mouse to screen coordinates
  (any command) --title SUBSTR                         act on a popup window instead of the main one
  tree       <by|od>                                   Win32 child-window geometry (BYOND controls are real HWNDs)
  skin                                                 OD skin dump geometry (needs od-client --skin-dump)
  perf       [seconds]                                 server CPU/RAM + metrics deltas, client FPS/CPU
  threads    <od-server|od-client|...> [seconds]       exact per-thread CPU with names
  trace      <od-client|od-server> [seconds]           dotnet-trace sample + main-thread hot path summary
  scene      <name> [W H] [-D DEF ...] [--wait S] [--od-only] [--server-cvar k=v]  run scenes/<name>/scene.dme on both engines, side-by-side shot
  scene-prestart <scene args>                          start that scene's server now, world held until scene takes it
  bench      [scene]                                   headless per-operation timings, BYOND vs OD (one engine at a time)
  (any command) --scene                                act on the scene engines (shot/click/key/windows/tree)
  parity     <suite> [--od-only] [--build-only]         builtin proc parity vs BYOND golden (parity/README.md)
  stop       [scene|od|by|game|od-client|od-server|by-client|by-server|all]  kill this slot's harness-started processes
             by PID (game: od and by; all: game and scenes)
  status                                               what is running
"""
import io
import json, os, re, subprocess, sys, time, urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
from probe import read_state, state_file, write_state  # noqa: E402
import ports  # noqa: E402
import roundlock  # noqa: E402
import safestart  # noqa: E402
STATE = state_file(HERE / "state.json")  # one per slot (HARNESS-8)
OUT = HERE / "out"
OD = Path(os.environ.get("OD_ROOT", HERE.parents[1]))
BYOND = Path(os.environ.get("BYOND_BIN", r"C:\Program Files (x86)\BYOND\bin"))
# ODH_SLOT=N (1, 2, ...): a second harness (another worktree) beside this one, on its own ports and client
# data folders (probe.slot_name)
SLOT = int(os.environ.get("ODH_SLOT", "0"))
# Background mode (client windows take no focus, stay under other windows, make no sound) is the default when the
# output is not a terminal: a test run by a script or an agent. A person at a terminal gets normal windows.
# ODH_BACKGROUND=0 or 1 sets it by hand. In the environment, so win32.ps1 and child harness scripts see it too.
if os.environ.get("ODH_BACKGROUND") is None and not (sys.stdout and sys.stdout.isatty()):
    os.environ["ODH_BACKGROUND"] = "1"
OD_PORT, OD_TOPIC, BY_PORT, METRICS = map(ports.port, (26400, 26401, 25999, 44880))
# An OD server listens on loopback only: Windows Firewall asks about each new exe path that listens on the
# network, and its prompt covers the windows the tests click. ODH_PUBLIC=1 lets other machines connect.
LOCAL_ONLY = [] if os.environ.get("ODH_PUBLIC") else ["--cvar", "net.bindto=127.0.0.1", "--cvar", "status.enabled=false"]
# Test clients write no client log file: it would push the player's own log (logs/client.log in the user data) out.
# A --cvar after this one can turn it on (the client log case).
NO_FILE_LOG = ["--cvar", "log.client_file=false"]
WIN32 = HERE / "win32.ps1"


def load():
    return read_state(STATE)


def save(s):
    write_state(STATE, s)


def _kernel32():
    import ctypes
    from ctypes import wintypes
    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.OpenProcess.restype = wintypes.HANDLE
    k.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
    k.GetExitCodeProcess.argtypes = (wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD))
    k.TerminateProcess.argtypes = (wintypes.HANDLE, wintypes.UINT)
    k.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
    k.CloseHandle.argtypes = (wintypes.HANDLE,)
    return k, ctypes, wintypes


def alive(pid):
    # OpenProcess, not tasklist: tasklist costs 0.3 s a call, and the harness asks often
    if not pid:
        return False
    k, ctypes, wintypes = _kernel32()
    h = k.OpenProcess(0x1000, False, int(pid))  # PROCESS_QUERY_LIMITED_INFORMATION
    if not h:
        return False
    code = wintypes.DWORD()
    ok = k.GetExitCodeProcess(h, ctypes.byref(code))
    k.CloseHandle(h)
    return bool(ok) and code.value == 259  # STILL_ACTIVE


def children(pid):
    """The processes whose parent is pid, newest last (a toolhelp snapshot: no names, no tasklist)"""
    if not pid:
        return []
    import ctypes
    from ctypes import wintypes

    class Entry(ctypes.Structure):
        _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD), ("th32ProcessID", wintypes.DWORD),
                    ("th32DefaultHeapID", ctypes.c_size_t), ("th32ModuleID", wintypes.DWORD),
                    ("cntThreads", wintypes.DWORD), ("th32ParentProcessID", wintypes.DWORD),
                    ("pcPriClassBase", ctypes.c_long), ("dwFlags", wintypes.DWORD), ("szExeFile", ctypes.c_wchar * 260)]
    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
    k.Process32FirstW.argtypes = k.Process32NextW.argtypes = (wintypes.HANDLE, ctypes.POINTER(Entry))
    k.CloseHandle.argtypes = (wintypes.HANDLE,)
    snap = k.CreateToolhelp32Snapshot(0x2, 0)  # TH32CS_SNAPPROCESS
    found = []
    e = Entry()
    e.dwSize = ctypes.sizeof(Entry)
    ok = k.Process32FirstW(snap, ctypes.byref(e))
    while ok:
        if e.th32ParentProcessID == int(pid) and e.th32ProcessID != int(pid):
            found.append(e.th32ProcessID)
        ok = k.Process32NextW(snap, ctypes.byref(e))
    k.CloseHandle(snap)
    return [c for c in found if alive(c)]


def server_pid(pid):
    """The process that runs the server: since world.Reboot() support (2026-12-18) OpenDreamServer.exe is a small host
    that runs the server as its child, a new child at each reboot. The recorded (host) pid when it has no child."""
    kids = children(pid) if alive(pid) else []
    return kids[-1] if kids else pid


def kill(pid):
    """Stop a process and its child processes, each waited for until it is gone. A server's host kills its child
    through a job object when it dies, but a /tg/ server then takes seconds to end and keeps its dlls locked: waited
    for here, so a copy over bin right after a stop works (2026-12-18). The children are read before the kill."""
    kids = children(pid)
    _kill_one(pid)
    for kid in kids:
        _kill_one(kid)


def _kill_one(pid):
    k, _, _ = _kernel32()
    h = k.OpenProcess(0x0001 | 0x00100000 | 0x1000, False, int(pid))  # TERMINATE, SYNCHRONIZE, QUERY_LIMITED
    if not h:
        subprocess.run(["taskkill", "/PID", str(pid), "/F"], capture_output=True)
        return
    k.TerminateProcess(h, 1)
    k.WaitForSingleObject(h, 30000)
    k.CloseHandle(h)


def test_config_env(log):
    """A test client's config file (engine env ROBUST_CONFIG_FILE): new and empty at each start, so the client runs
    at the defaults and never reads or writes the user's client_config.toml. A case that set ROBUST_CONFIG_FILE
    itself (its own file, kept over a restart) keeps it."""
    if os.environ.get("ROBUST_CONFIG_FILE"):
        return {}
    path = OUT / f"client_config_test_s{SLOT}_{Path(log).stem}.toml"
    path.unlink(missing_ok=True)
    return {"ROBUST_CONFIG_FILE": str(path)}


def spawn(args, log, cwd, env=None, user_config=False):
    """user_config: an OD client of the user's own play session (no test probe) reads the user's config; every other
    OD client gets a test config (test_config_env)"""
    OUT.mkdir(exist_ok=True)
    if Path(args[0]).name == "OpenDreamClient.exe" and not user_config:
        env = {**(env or {}), **test_config_env(log)}
        # A test client never goes fullscreen or maximized for real (opendream.test_fullscreen_size stands in)
        args = [*args, "--cvar", "opendream.test_window_kept=true"]
    # ODH_BACKGROUND=1: OD client windows do not take the focus or come to the front (engine env
    # ROBUST_WINDOW_BACKGROUND). For tests that run while the user works; real key or click helpers still
    # bring the window to the front themselves.
    if os.environ.get("ODH_BACKGROUND") == "1":
        # ... and they make no sound: master volume 0 (a cvar from the environment), browser audio muted
        env = {**(env or {}), "ROBUST_WINDOW_BACKGROUND": "1", "ROBUST_CVAR_audio__mastervolume": "0"}
    if env:
        env = {**os.environ, **env}
    # The last client's log is kept: a reused client that broke is replaced, and its log held the cause
    if Path(args[0]).name == "OpenDreamClient.exe" and Path(log).exists():
        try:
            os.replace(log, Path(log).with_suffix(".prev.log"))
        except OSError:
            pass
    server = Path(args[0]).name.lower() in ("opendreamserver.exe", "dreamdaemon.exe")
    if server and ports.problem():
        raise SystemExit(ports.problem())
    is_round = server and any(safestart.is_round(Path(cwd) / str(x).split("=", 1)[-1]) for x in args[1:])
    locked = is_round and not safestart.by_hand()
    if locked:
        safestart.take_lock(f"{Path(cwd).name} slot {SLOT}")
    safestart.wait_memory("round" if is_round else "scene", f"({Path(args[0]).name})")
    f = open(log, "w", encoding="utf-8", errors="replace")
    # Fully detached, so a calling shell never waits on the child's inherited handles
    p = subprocess.Popen(args, cwd=cwd, env=env, stdin=subprocess.DEVNULL, stdout=f, stderr=subprocess.STDOUT, close_fds=True,
                         creationflags=subprocess.CREATE_NEW_PROCESS_GROUP | subprocess.DETACHED_PROCESS)
    if locked:
        roundlock.set_game(p.pid)
    if Path(args[0]).name == "OpenDreamServer.exe" and LOG_CAP_MB > 0:
        subprocess.Popen([sys.executable, "-I", str(HERE / "odh.py"), "logguard", str(p.pid), str(log), str(LOG_CAP_MB)],
                         stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, close_fds=True,
                         creationflags=subprocess.CREATE_NEW_PROCESS_GROUP | subprocess.DETACHED_PROCESS)
    return p.pid


# A server that loops on an error can fill the disk (HARNESS-6: 6.3 GB in 3 min). A guard process stops the server
# when its log passes ODH_LOG_CAP_MB (default 1024; 0: no guard).
LOG_CAP_MB = float(os.environ.get("ODH_LOG_CAP_MB", "1024"))


def cmd_logguard(a):
    pid, log, cap = int(a[0]), Path(a[1]), float(a[2])
    while alive(pid):
        try:
            size = log.stat().st_size
        except OSError:
            size = 0
        if size > cap * 2 ** 20:
            kill(pid)
            with open(log, "a", encoding="utf-8") as f:
                f.write(f"\nodh logguard: server {pid} stopped: its log passed {cap:g} MB (ODH_LOG_CAP_MB)\n")
            return
        time.sleep(0.5)


ECHO_POS = 0  # how much of the server log play has printed


def echo_log(log):
    """Print the part of the log that was not printed yet (whole lines only)"""
    global ECHO_POS
    try:
        with open(log, "rb") as f:
            f.seek(ECHO_POS)
            data = f.read()
    except FileNotFoundError:
        return
    data = data[:data.rfind(b"\n") + 1]
    if data:
        ECHO_POS += len(data)
        sys.stdout.write(data.decode("utf-8", errors="replace").replace("\r\n", "\n"))
        sys.stdout.flush()


def log_end(log, count=6):
    """The last error lines of a log, or its last lines"""
    try:
        lines = [x for x in Path(log).read_text("utf-8", "replace").splitlines() if x.strip()]
    except OSError:
        return "(no log)"
    bad = [x for x in lines if re.search(r"\[(ERRO|FATL)\]|Exception|out of memory", x, re.I)]
    return "\n".join(f"  log: {x[:240]}" for x in (bad or lines)[-count:])


def wait_log(log, pattern, timeout, pid=None, echo=False):
    rx = re.compile(pattern)
    t0 = last_alive = time.time()
    while time.time() - t0 < timeout:
        if echo:
            echo_log(log)
        try:
            for line in Path(log).read_text(encoding="utf-8", errors="replace").splitlines():
                if rx.search(line):
                    return line, time.time() - t0
        except FileNotFoundError:
            pass
        # tasklist costs 0.2 s: ask it now and then, and read the log often
        if pid and time.time() - last_alive > 2:
            last_alive = time.time()
            if not alive(pid):
                raise SystemExit(f"process {pid} exited; see {log}\n{log_end(log)}")
        time.sleep(0.1)
    raise SystemExit(f"timed out after {timeout}s waiting for /{pattern}/ in {log}")


def wait_by_port(port, pid, timeout=30):
    """Wait until DreamDaemon accepts a connection on its port. Start DreamSeeker only after this: a DreamSeeker with
    no server opens a "connection failed" window on the user's desktop. On failure, stop the server and exit."""
    import socket
    t0 = time.time()
    while time.time() - t0 < timeout:
        try:
            with socket.create_connection(("127.0.0.1", port), timeout=0.5):
                return
        except OSError:
            pass
        if not alive(pid):
            break
        time.sleep(0.2)
    if alive(pid):
        kill(pid)
    raise SystemExit(f"DreamDaemon (pid {pid}) does not listen on port {port}; no DreamSeeker started. A port in a "
                     "Windows excluded range (netsh int ipv4 show excludedportrange protocol=tcp) fails: use --by-port N")


SUB = {}  # finer timings inside scene phases (ODH-TIMING sub_*); not part of the phase sum
TITLE = None  # --title X on any command targets a popup window by title substring
PREFIX = ""   # --scene on any command acts on the scene engines instead of the game ones
SCENE_OD_PORT, SCENE_OD_TOPIC, SCENE_BY_PORT = map(ports.port, (26410, 26411, 26010))
# Two places for a scene server, so the next scene's server (scene-prestart) can start beside the running one
SCENE_PORTS = [(SCENE_OD_PORT, SCENE_OD_TOPIC, OUT / "scene_od_server.log"),
               (SCENE_OD_PORT + 20, SCENE_OD_TOPIC + 20, OUT / "scene_od_server2.log")]
SPARE = state_file(OUT / "scene_spare.json")  # the prestarted server; its own file, as scene-prestart runs beside other commands
SCENES = HERE / "scenes"


def ps(cmd, pid, *extra):
    if TITLE:
        extra = (*extra, "-Title", TITLE)
    # win32.ps1 prints UTF-8, so dialog text with non-Latin characters decodes
    r = subprocess.run(["pwsh", "-NoProfile", "-File", str(WIN32), cmd, "-ProcessId", str(pid), *map(str, extra)],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    out = (r.stdout + r.stderr).strip()
    if r.returncode:
        raise SystemExit(out)
    return out


def engines(which):
    s = load()
    pids = {"od": s.get(PREFIX + "od_client"), "by": s.get(PREFIX + "by_client")}
    sel = ["od", "by"] if which == "both" else [which]
    res = [(e, pids[e]) for e in sel if pids[e] and alive(pids[e])]
    if not res:
        raise SystemExit(f"no running client for {which}")
    return res


def envs(a):
    """--env K=V (repeatable) for engine launches"""
    return dict(a[i + 1].split("=", 1) for i, x in enumerate(a) if x == "--env") or None


def cvars(a):
    """--cvar k=v (repeatable) passthrough for engine launches"""
    return sum((["--cvar", a[i + 1]] for i, x in enumerate(a) if x == "--cvar"), [])


def scene_client_cvars(a):
    """Scene client cvars: --cvar, then env ODH_CLIENT_CVARS "k=v;k=v" (run cases with a client option, e.g.
    ODH_CLIENT_CVARS=opendream.smooth_rotate=true)"""
    extra = [x for x in os.environ.get("ODH_CLIENT_CVARS", "").split(";") if x.strip()]
    res = cvars(a) + sum((["--cvar", x.strip()] for x in extra), [])
    # A probe for every scene client: shot and film read the client's own frames (HARNESS-12)
    if not any(x.startswith("opendream.test_probe_dir=") for x in res):
        from probe import slot_name
        res += ["--cvar", f"opendream.test_probe_dir={slot_name('odshot')}"]
    return res


def cmd_od_server(a):
    game = Path(a[0]).resolve()
    js = game / (a[a.index("--json") + 1] if "--json" in a else next(game.glob("*.json")).name)
    wait = a[a.index("--wait") + 1] if "--wait" in a else r"Initializations complete"
    log = OUT / "od_server.log"
    pid = spawn([str(OD / "bin/Content.Server/OpenDreamServer.exe"),
                 *LOCAL_ONLY, "--cvar", f"net.port={OD_PORT}", "--cvar", f"opendream.topic_port={OD_TOPIC}",
                 "--cvar", f"opendream.json_path={js}", "--cvar", "metrics.enabled=true",
                 "--cvar", f"metrics.port={METRICS}", *cvars(a)], log, game, envs(a))
    s = load(); s.update(od_server=pid, od_server_log=str(log), game=str(game)); save(s)
    line, dt = wait_log(log, wait, 900, pid, echo="--echo" in a)
    print(f"od-server pid={pid} ready in {dt:.1f}s: {line.strip()}", flush=True)


def spawn_client(args, log, cwd, timeout, saved, **how):
    """Start an OD client and wait until it draws; saved(pid) records it first. (pid, seconds). Windows can refuse a new
    window's OpenGL context ("SDL_GL_MakeCurrent failed"), and the client ends: such a start is made once more"""
    for again in (True, False):
        pid = spawn(args, log, cwd, **how)
        saved(pid)
        try:
            return pid, wait_log(log, "RENDERPERF", timeout, pid)[1]
        except SystemExit:
            if not again or alive(pid) or "SDL_GL_MakeCurrent failed" not in Path(log).read_text("utf-8", "replace"):
                raise
            print(f"client started again: Windows gave it no OpenGL context\n{log_end(log)}", flush=True)
            time.sleep(1)


def cmd_od_client(a):
    game = Path(a[0]).resolve()
    second = "--second" in a
    key = "od_client2" if second else "od_client"
    log = OUT / f"{key}.log"
    address = a[a.index("--address") + 1] if "--address" in a else "127.0.0.1"
    # --scene: join the running scene's server
    port = load().get("scene_od_port", SCENE_OD_PORT) if "--scene" in sys.argv else OD_PORT
    args = [str(OD / "bin/Content.Client/OpenDreamClient.exe"), "--connect", "--connect-address",
            f"udp://{address}:{port}"]
    # --plain: as play.bat starts a player's client: no cvar at all (no probe, no renderperf); shot/film still work
    plain = "--plain" in a
    if not plain:
        args += ["--cvar", "opendream.debug_renderperf=true", *NO_FILE_LOG]
    if "--username" in a:
        args += ["--username", a[a.index("--username") + 1]]
    if "--uncapped" in a:
        args += ["--cvar", "display.vsync=false"]
    if not plain:
        args += cvars(a)
    if "--skin-dump" in a:
        args += ["--cvar", "opendream.skin_dump_path=/odh_skin_dump.json", "--cvar", "opendream.skin_dump_delay=20"]
    # The user's own session (play.cmd / play / od-client with no test probe) keeps the user's config; a client with
    # the test probe (play --cvar opendream.test_probe_dir=..., tour, regress cases) is a test client
    user_session = not any(x.startswith("opendream.test_probe_dir=") for x in args)
    def saved(pid):
        s = load(); s.update({key: pid, f"{key}_log": str(log), f"{key}_cvars": args[4:]}); save(s)
    if "--no-wait" in a or plain:
        pid = spawn(args, log, game, user_config=user_session)
        saved(pid)
        print(f"od-client pid={pid} started")
        return
    pid, dt = spawn_client(args, log, game, 300, saved, user_config=user_session)
    print(f"od-client pid={pid} rendering after {dt:.1f}s")


def cmd_by_server(a):
    game, dmb = Path(a[0]).resolve(), a[1]
    pid = spawn([str(BYOND / "dreamdaemon.exe"), dmb, str(BY_PORT), "-trusted", "-invisible"], OUT / "by_server.log", game)
    s = load(); s.update(by_server=pid); save(s)
    print(f"by-server pid={pid} port={BY_PORT} (world.log goes to its own window; DreamSeeker can connect once it is up)")


def cmd_by_client(a):
    wait_by_port(BY_PORT, load().get("by_server"), 120)
    pid = spawn([str(BYOND / "dreamseeker.exe"), f"byond://127.0.0.1:{BY_PORT}"], OUT / "by_client.log", HERE)
    s = load(); s.update(by_client=pid); save(s)
    # DreamSeeker's window appears once the connection lands.
    for _ in range(120):
        try:
            ps("tree", pid)
            print(f"by-client pid={pid} has a window")
            return
        except SystemExit:
            time.sleep(1)
    raise SystemExit("DreamSeeker never opened a window")


def od_compile_args(defs, dme):
    """DMCompiler arguments (no exe) of a harness compile; the fingerprint of the json records them"""
    return ["--suppress-unimplemented", *sum((["--define", d] for d in defs), []), str(dme)]


def od_fresh(dme, defs):
    """(json of dme is up to date for these defines, why not, record after a compile): see fingerprint.py"""
    sys.path.insert(0, str(HERE))
    import fingerprint
    dme = Path(dme)
    return fingerprint.check(dme.with_suffix(".json"), dme, od_compile_args(defs, dme.name))


def cmd_compile_od(a):
    game, dme = Path(a[0]).resolve(), a[1]
    defs = [x for i, x in enumerate(a) if i > 0 and a[i - 1] == "-D"]
    args = [str(OD / "bin/DMCompiler/DMCompiler.exe"), *od_compile_args(defs, dme)]
    t0 = time.time()
    r = subprocess.run(args, cwd=game, capture_output=True, text=True)
    out = r.stdout + r.stderr
    keep = [l for l in out.splitlines() if re.search(r"error|Compiling|succeeded|failed|^\s+\S.*\d+%|Total time|Peak memory", l, re.I)]
    print("\n".join(keep[-40:]))
    print(f"exit={r.returncode} wall={time.time() - t0:.1f}s")
    return r.returncode


def cmd_compile_by(a):
    """compile-by <game_dir> <x.dme> [-D DEF ...]: BYOND dm.exe with defines (no edits to the game's files)"""
    game, dme = Path(a[0]).resolve(), a[1]
    defs = [x for i, x in enumerate(a) if i > 0 and a[i - 1] == "-D"]
    t0 = time.time()
    r = subprocess.run([str(BYOND / "dm.exe"), *[f"-D{d}" for d in defs], dme], cwd=game, capture_output=True, text=True)
    print(chr(10).join(l for l in r.stdout.splitlines() if re.search(r"error|warning|Total time|dmb", l))[-3000:])
    print(f"exit={r.returncode} wall={time.time() - t0:.1f}s")


def cmd_place(a):
    which = a[0] if a else "both"
    w, h = (int(a[1]), int(a[2])) if len(a) >= 3 else (1600, 900)
    # Side by side, OD left and DreamSeeker right, so whoever is watching sees both
    for e, pid in engines(which):
        print(e, ps("place", pid, "-W", w, "-H", h, "-X", 0 if e == "od" else w, "-Y", 0))


def os_capture(a):
    """(args without --os, OS capture asked: --os or ODH_CAPTURE=os)"""
    return [x for x in a if x != "--os"], "--os" in a or os.environ.get("ODH_CAPTURE") == "os"


def client_probe(pid):
    """The test probe of the harness OD client with this pid, or None (no probe dir: a --plain client)"""
    s = load()
    for key in ("scene_od_client", "od_client", "od_client2"):
        if s.get(key) != pid:
            continue
        cv = s.get(f"{key}_cvars", [])
        name = next((v.split("=", 1)[1] for k, v in zip(cv, cv[1:])
                     if k == "--cvar" and v.startswith("opendream.test_probe_dir=")), None)
        if name:
            from probe import Probe
            return Probe(name)
    return None


def od_picture(pid, a, os_cap):
    """The probe to take an OD client's picture from, or None for an OS capture (says why)"""
    if os_cap:
        return None
    probe = client_probe(pid)
    if probe is None:
        print("shot: this OD client has no test probe: OS capture (black while the screen is locked)")
    return probe


def cmd_film(a):
    """film <od|by> <ms> <name> [--os]: window shots in a loop for ms, into out/<name>_<engine>/<ms since start>.png.
    OD with a probe: each frame the client drew (clientshot.film)."""
    a, os_cap = os_capture(a)
    which, ms, name = a[0], int(a[1]), a[2]
    for e, pid in engines(which):
        out = OUT / f"{PREFIX}{name}_{e}"
        probe = od_picture(pid, a, os_cap) if e == "od" else None
        if probe:
            import clientshot
            print(clientshot.film(probe, pid, ms, out, TITLE))
        else:
            print(ps("film", pid, "-Ms", ms, "-Out", out))


def shot_client_black(f, out):
    """The client area box of a win32.ps1 shot, if all its pixels are black; else None"""
    m = re.search(r"client=(-?\d+),(-?\d+),(\d+)x(\d+)", out)
    if not m:
        return None
    from PIL import Image
    x, y, w, h = map(int, m.groups())
    if w < 8 or h < 8:
        return None
    box = (x, y, x + w, y + h)
    with Image.open(f) as im:
        return box if max(hi for _, hi in im.convert("RGB").crop(box).getextrema()) == 0 else None


def od_shot_not_black(pid, f, out):
    """HARNESS-11: PrintWindow gave all-black OD shots for minutes while the client drew (its own frame dumps were
    right; 4 cases in a suite run with other slots busy). Then: wait for 2 drawn frames and shoot again; still black:
    put the client's own frame (probe framedump) in the client area."""
    box = shot_client_black(f, out)
    if not box:
        return
    s = load()
    name = next((v.split("=", 1)[1] for v in s.get("scene_od_client_cvars", [])[1::2]
                 if v.startswith("opendream.test_probe_dir=")), None)
    probe = None
    if name and s.get("scene_od_client") == pid:
        sys.path.insert(0, str(HERE))
        from probe import Probe
        probe = Probe(name)
    print(f"shot: OD client area all black (PrintWindow); shoot again after 2 drawn frames: {f.name}")
    try:
        if probe:
            probe.framewatch(2)
        box = shot_client_black(f, ps("shot", pid, "-Out", f))
        if not box or not probe:
            print("shot: again: " + ("not black" if not box else "still black, no probe to take the client's frame"))
            return
        probe.framedump(1, 1)
        frames = sorted((probe.dir / "framedump").glob("*.png"))
        if not frames:
            print("shot: still black, and no frame from the client")
            return
        from PIL import Image
        with Image.open(f) as im, Image.open(frames[-1]) as fr:
            im = im.convert("RGB")
            im.paste(fr.convert("RGB").crop((0, 0, box[2] - box[0], box[3] - box[1])), box[:2])
        im.save(f)
        print(f"shot: still black: the client's own frame put in the client area {box}")
    except Exception as e:  # noqa: BLE001 - keep the black shot; the case reports it
        print(f"shot: black-shot retry failed: {type(e).__name__}: {e}")


def window_shot(e, pid, f, os_cap):
    """One picture of a client window into f; the line it prints. OD with a probe: the client's own frame
    (clientshot.shot, HARNESS-12), else PrintWindow."""
    probe = od_picture(pid, [], os_cap) if e == "od" else None
    if probe:
        import clientshot
        out = clientshot.shot(probe, pid, f, TITLE)
        box = shot_client_black(f, out)
        if box:
            print(f"shot: the client's own frame is all black in the client area {box}")
        return out
    out = ps("shot", pid, "-Out", f)
    if e == "od":
        print(out)
        od_shot_not_black(pid, f, out)
        return ""
    return out


def cmd_shot(a):
    a, os_cap = os_capture(a)
    name, which = a[0], (a[1] if len(a) > 1 else "both")
    OUT.mkdir(exist_ok=True)
    files = []
    for e, pid in engines(which):
        f = OUT / f"{PREFIX}{name}_{e}.png"
        out = window_shot(e, pid, f, os_cap)
        if out:
            print(out)
        files.append(f)
    if len(files) == 2:
        combo = OUT / f"{PREFIX}{name}.png"
        script = (
            "Add-Type -AssemblyName System.Drawing;"
            f"$a=[Drawing.Image]::FromFile('{files[0]}');$b=[Drawing.Image]::FromFile('{files[1]}');"
            "$w=$a.Width+$b.Width+8;$h=[Math]::Max($a.Height,$b.Height);"
            "$c=New-Object Drawing.Bitmap $w,$h;$g=[Drawing.Graphics]::FromImage($c);$g.Clear([Drawing.Color]::Magenta);"
            "$g.DrawImage($a,0,0,$a.Width,$a.Height);$g.DrawImage($b,$a.Width+8,0,$b.Width,$b.Height);"
            f"$c.Save('{combo}');$a.Dispose();$b.Dispose()")
        subprocess.run(["pwsh", "-NoProfile", "-Command", script], check=True)
        print(f"side-by-side (OD left, BYOND right): {combo}")


def cmd_burst(a):
    """burst <name> <frames> <interval_ms> [od|by]: capture a run of screenshots and save them as <name>.gif"""
    from PIL import Image
    a, os_cap = os_capture(a)
    name, frames, interval = a[0], int(a[1]), int(a[2])
    which = a[3] if len(a) > 3 else "by"
    OUT.mkdir(exist_ok=True)
    images = []
    for i in range(frames):
        start = time.time()
        for e, pid in engines(which):
            f = OUT / f"{PREFIX}{name}_{i:03d}_{e}.png"
            window_shot(e, pid, f, os_cap)
            images.append(Image.open(f).convert("RGB"))
        time.sleep(max(0, interval / 1000 - (time.time() - start)))
    gif = OUT / f"{PREFIX}{name}.gif"
    images[0].save(gif, save_all=True, append_images=images[1:], duration=interval, loop=0)
    print(f"{len(images)} frames -> {gif}")


def cmd_click(a):
    which, x, y = a[0], int(a[1]), int(a[2])
    extra = (["-Button", "right"] if "--right" in a else []) + (["-Double"] if "--double" in a else [])
    if "--hover" in a:
        extra = ["-Button", "none"]
    for e, pid in engines(which):
        print(e, ps("click", pid, "-X", x, "-Y", y, *extra))
        time.sleep(0.3)


def no_activate(a):
    """--no-activate: send keys to whatever window of the client has the focus now (it must be in front)"""
    if "--no-activate" not in a:
        return a, ()
    return [x for x in a if x != "--no-activate"], ("-NoActivate",)


def cmd_key(a):
    a, extra = no_activate(a)
    for e, pid in engines(a[0]):
        print(e, ps("key", pid, "-Keys", a[1], *extra))


def cmd_hold(a):
    """hold <od|by|both> <key letter or vk number> [ms]: hold a key down (with auto-repeat), then release"""
    a, extra = no_activate(a)
    which, key = a[0], a[1]
    vk = ord(key.upper()) if len(key) == 1 else int(key, 0)
    ms = a[2] if len(a) > 2 else "1000"
    for e, pid in engines(which):
        print(e, ps("hold", pid, "-Vk", vk, "-Ms", ms, *extra))
        time.sleep(0.5)


def cmd_focus(a):
    """focus <od|by>: the active window and focused control as JSON (no input, no focus change)"""
    for e, pid in engines(a[0] if a else "by"):
        print(ps("focus", pid))


def cmd_seq(a):
    """seq <od|by|both> 'D+ 300 W+ 200 D- 300 W-': play overlapping presses; held keys auto-repeat"""
    for e, pid in engines(a[0]):
        print(e, ps("seq", pid, "-Seq", a[1]))
        time.sleep(0.5)


def cmd_close(a):
    """close <od|by> --title hwnd:N: WM_CLOSE to one window of the client"""
    for e, pid in engines(a[0]):
        print(e, ps("close", pid))


def cmd_windows(a):
    for e, pid in engines(a[0] if a else "both"):
        print(f"[{e}]")
        print(ps("windows", pid))


def cmd_menus(a):
    """menus <od|by> [dir]: the open native popup menus as JSON (entries, place); with dir, a screen shot of each"""
    for e, pid in engines(a[0]):
        print(ps("menus", pid, *(["-Out", a[1]] if len(a) > 1 else [])))


def cmd_cursor(a):
    """cursor <od|by> X Y: move the mouse to screen coordinates"""
    for e, pid in engines(a[0]):
        print(ps("cursor", pid, "-X", int(a[1]), "-Y", int(a[2])))


def cmd_tree(a):
    for e, pid in engines(a[0] if a else "by"):
        print(ps("tree", pid))


def cmd_skin(a):
    p = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "odh_skin_dump.json"
    d = json.loads(p.read_text(encoding="utf-8"))
    print("reference window", d["reference_window_size"])
    for k, v in d["elements"].items():
        if v.get("is-visible", "1") in ("1", "true"):
            extra = " ".join(f"{x}={v[x]}" for x in ("splitter", "left", "right", "is-vert") if x in v)
            print(f"{k:45} pos={v.get('pos', ''):>10} size={v.get('size', ''):>10} {extra}")


def metrics():
    out = {}
    try:
        text = urllib.request.urlopen(f"http://localhost:{METRICS}/metrics", timeout=10).read().decode()
    except OSError:
        return out
    for line in text.splitlines():
        m = re.match(r"^(\S+?)(\{.*\})?\s+(\S+)$", line)
        if m and not line.startswith("#") and re.search(r"_(sum|count|total)$", m.group(1)):
            try:
                out[m.group(1) + (m.group(2) or "")] = float(m.group(3))
            except ValueError:
                pass
    return out


def tree_stats(pids):
    """CPU seconds and private memory summed over each pid and all its descendants (browser helpers etc.)"""
    cmd = r"""
$all = Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId, Name, KernelModeTime, UserModeTime, PrivatePageCount, CreationDate
$kids = @{}; foreach ($p in $all) { $kids[[int]$p.ParentProcessId] += ,$p }
$byId = @{}; foreach ($p in $all) { $byId[[int]$p.ProcessId] = $p }
foreach ($root in @(%s)) {
  $stack = @($root); $cpu = 0; $mem = 0; $n = 0
  while ($stack.Count) { $id = $stack[0]; $stack = @($stack | Select-Object -Skip 1)
    $p = $byId[$id]; if (-not $p) { continue }
    $cpu += ($p.KernelModeTime + $p.UserModeTime) / 1e7; $mem += $p.PrivatePageCount; $n++
    # A child older than its parent is an orphan whose real parent died and whose PID got reused
    foreach ($k in $kids[$id]) { if ($k.ProcessId -ne $id -and $k.CreationDate -ge $p.CreationDate) { $stack += [int]$k.ProcessId } } }
  "$root $cpu $mem $n"
}""" % ",".join(map(str, pids))
    r = subprocess.run(["pwsh", "-NoProfile", "-Command", cmd], capture_output=True, text=True)
    res = {}
    for line in r.stdout.splitlines():
        p = line.split()
        if len(p) == 4:
            res[int(p[0])] = (float(p[1]), int(float(p[2])), int(p[3]))
    return res


def proc_stats(pids):
    pids = [p for p in pids if p]
    if not pids:
        return {}
    cmd = ("Get-Process -Id " + ",".join(map(str, pids)) + " -ErrorAction SilentlyContinue | ForEach-Object {"
           " \"$($_.Id) $($_.ProcessName) $($_.TotalProcessorTime.TotalSeconds) $($_.WorkingSet64)\" }")
    r = subprocess.run(["pwsh", "-NoProfile", "-Command", cmd], capture_output=True, text=True)
    res = {}
    for line in r.stdout.splitlines():
        p = line.split()
        if len(p) == 4:
            res[int(p[0])] = (p[1], float(p[2]), int(p[3]))
    return res


def byond_webview_root():
    """DreamSeeker's browser controls run in a WebView2 tree owned by byond.exe, not under dreamseeker.exe"""
    cmd = ("Get-CimInstance Win32_Process -Filter \"Name='msedgewebview2.exe'\" | Where-Object { "
           "$_.CommandLine -notmatch '--type=' -and $_.CommandLine -like '*BYOND*cache*WebView2*' } | "
           "Select-Object -First 1 -ExpandProperty ProcessId")
    r = subprocess.run(["pwsh", "-NoProfile", "-Command", cmd], capture_output=True, text=True)
    return int(r.stdout.strip()) if r.stdout.strip().isdigit() else None


def cmd_perf(a):
    secs = float(a[0]) if a else 30
    s = load()
    pids = [s.get(PREFIX + k) for k in ("od_server", "od_client", "by_server", "by_client") if alive(s.get(PREFIX + k))]
    # The OD server's numbers are its child's (the host is a small process)
    pids = [server_pid(p) if p == s.get(PREFIX + "od_server") else p for p in pids]
    log = str(OUT / "scene_od_client.log") if PREFIX else s.get("od_client_log")
    log_start = Path(log).stat().st_size if log and Path(log).exists() else 0
    wv = byond_webview_root() if alive(s.get(PREFIX + "by_client")) else None
    tree_pids = pids + ([wv] if wv else [])
    m0, p0, tr0, t0 = metrics(), proc_stats(pids), tree_stats(tree_pids), time.time()
    time.sleep(secs)
    m1, p1, tr1, dt = metrics(), proc_stats(pids), tree_stats(tree_pids), time.time() - t0
    print(f"window {dt:.1f}s")
    for pid, (n, cpu, ws) in p1.items():
        if pid in p0:
            line = f"  {n:16} pid={pid:6} cpu={100 * (cpu - p0[pid][1]) / dt:6.1f}% of a core  ram={ws / 2**20:7.0f} MiB"
            if pid in tr0 and pid in tr1 and tr1[pid][2] > 1:
                line += (f"   | with {tr1[pid][2] - 1} child procs: cpu={100 * (tr1[pid][0] - tr0[pid][0]) / dt:6.1f}%"
                         f"  private={tr1[pid][1] / 2**20:7.0f} MiB")
            print(line)
    if wv and wv in tr0 and wv in tr1:
        print(f"  BYOND WebView2 tree (DreamSeeker's browsers, {tr1[wv][2]} procs): "
              f"cpu={100 * (tr1[wv][0] - tr0[wv][0]) / dt:6.1f}%  private={tr1[wv][1] / 2**20:7.0f} MiB")
    if log and log_start:
        with open(log, encoding="utf-8", errors="replace") as f:
            f.seek(log_start)
            perf = [l for l in f.read().splitlines() if "RENDERPERF" in l]
        if perf:
            print("  od-client last RENDERPERF:", perf[-1].split("RENDERPERF", 1)[1].strip(), f"({len(perf)} samples)")
    rows = []
    for k, v in m1.items():
        if k.split("{")[0].endswith("_sum") and v - m0.get(k, 0) > 0:
            ck = k.replace("_sum", "_count", 1)
            rows.append((v - m0.get(k, 0), m1.get(ck, 0) - m0.get(ck, 0), k))
    for d, c, k in sorted(rows, reverse=True)[:15]:
        print(f"  {d / dt * 100:6.2f}% n={int(c):7d} mean={1000 * d / max(c, 1):8.3f}ms {k}")
    for k in ("dotnet_gc_allocated_bytes_total", "system_runtime_total_pause_time_by_gc_total"):
        if k in m1:
            print(f"  {k}: {(m1[k] - m0.get(k, 0)) / dt:,.0f}/s")


def cmd_threads(a):
    """threads <od-server|od-client|by-server|by-client> [seconds]: exact per-thread CPU with thread names"""
    which, secs = a[0], (a[1] if len(a) > 1 else "20")
    pid = load().get(PREFIX + which.replace("-", "_"))
    if not alive(pid):
        raise SystemExit(f"{which} not running")
    if which == "od-server":
        pid = server_pid(pid)
    r = subprocess.run(["pwsh", "-NoProfile", "-File", str(HERE / "threads.ps1"), "-ProcessId", str(pid), "-Seconds", secs],
                       capture_output=True, text=True)
    print((r.stdout + r.stderr).strip())


def cmd_trace(a):
    which, secs = a[0], int(a[1]) if len(a) > 1 else 20
    pid = load().get(which.replace("-", "_"))
    if not alive(pid):
        raise SystemExit(f"{which} not running")
    if which == "od-server":
        pid = server_pid(pid)
    OUT.mkdir(exist_ok=True)
    base = OUT / f"{which}_{int(time.time())}.nettrace"
    subprocess.run(["dotnet-trace", "collect", "-p", str(pid), "--profile", "dotnet-sampled-thread-time",
                    "--duration", f"00:00:00:{secs:02d}", "--format", "speedscope", "-o", str(base)],
                   check=True, capture_output=True)
    ss = base.with_suffix(".speedscope.json")
    subprocess.run([sys.executable, "-I", str(HERE / "speedscope.py"), str(ss), "auto", "40"])


def cmd_scene(a):
    """scene <name> [W H] [--wait SECS] [--od-only] [--by-port N] [--dme FILE]: compile scenes/<name>/scene.dme with both compilers,
    boot both engines on the scene ports, size both windows the same and capture them side by side."""
    global PREFIX
    PREFIX = "scene_"
    a = list(a)
    name = a[0]
    rest = [x for x in a[1:] if not x.startswith("--")]
    w, h = (int(rest[0]), int(rest[1])) if len(rest) >= 2 else (900, 700)
    settle = int(a[a.index("--wait") + 1]) if "--wait" in a else 6
    od_only = "--od-only" in a
    by_only = "--by-only" in a
    defs = [x for i, x in enumerate(a) if i > 0 and a[i - 1] == "-D"]
    cv = [a[i + 1] for i, x in enumerate(a) if x in ("--cvar", "--server-cvar")]
    server_cvars = sum((["--cvar", a[i + 1]] for i, x in enumerate(a) if x == "--server-cvar"), [])
    by_port = int(a[a.index("--by-port") + 1]) if "--by-port" in a else SCENE_BY_PORT
    dme_name = a[a.index("--dme") + 1] if "--dme" in a else "scene.dme"
    opt_vals = [str(by_port), dme_name, str(settle)]
    rest = [x for x in rest if x not in defs and x != "-D" and x not in cv and x not in opt_vals]
    w, h = (int(rest[0]), int(rest[1])) if len(rest) >= 2 else (900, 700)
    d = SCENES / name
    dme = d / dme_name
    dmb = dme.with_suffix(".dmb").name
    if not dme.exists():
        raise SystemExit(f"no {dme}")
    tm = {"t": time.time()}

    def lap(k):
        now = time.time()
        tm[k] = tm.get(k, 0) + now - tm["t"]
        tm["t"] = now
    reuse = None
    if "--by-port" in a:
        # side instance: own state keys, so the default scene keeps running
        PREFIX = f"scene{by_port}_"
        st = load()
        for k in ("by_client", "by_server"):
            if alive(st.get(PREFIX + k)):
                subprocess.run(["taskkill", "/PID", str(st[PREFIX + k]), "/F"], capture_output=True)
            st.pop(PREFIX + k, None)
        save(st)
    else:
        t0 = time.time()
        reuse = reuse_client(a)
        SUB["stop_reuse_probe"] = time.time() - t0
        if reuse:
            cmd_stop(["scene-servers"])
        else:
            cmd_stop(["scene"], keep_spare=True)
    OUT.mkdir(exist_ok=True)
    lap("stop")

    fresh, mark = scene_compiled(dme, defs)
    if not by_only and not fresh:
        r = subprocess.run([str(OD / "bin/DMCompiler/DMCompiler.exe"), *od_compile_args(defs, dme_name)],
                           cwd=d, capture_output=True, text=True)
        if r.returncode:
            raise SystemExit("OD compile failed:\n" + r.stdout[-3000:] + r.stderr[-2000:])
        mark()
    if not od_only:
        r = subprocess.run([str(BYOND / "dm.exe"), *[f"-D{x}" for x in defs], dme_name], cwd=d, capture_output=True, text=True)
        if r.returncode or not re.search(r"\b0 errors", r.stdout):
            raise SystemExit("BYOND compile failed:\n" + r.stdout[-3000:])
    lap("compile")

    s = load()
    if by_only:
        s[PREFIX + "by_server"] = spawn([str(BYOND / "dreamdaemon.exe"), dmb, str(by_port), "-trusted", "-invisible"],
                                     OUT / f"{PREFIX}by_server.log", d)
        save(s)
        wait_by_port(by_port, s[PREFIX + "by_server"])
        s[PREFIX + "by_client"] = spawn([str(BYOND / "dreamseeker.exe"), f"byond://127.0.0.1:{by_port}"], OUT / f"{PREFIX}by_client.log", d)
        save(s)
        for e, pid in engines("by"):
            for _ in range(60):
                try:
                    print(e, ps("place", pid, "-W", w, "-H", h, "-X", 0, "-Y", 0))
                    break
                except SystemExit:
                    time.sleep(1)
        time.sleep(settle)
        cmd_shot([name + "".join("_" + x for x in defs), "by"])
        return
    # A server that scene-prestart started for this scene, its world held: start the world. Else a new server.
    spare, busy = take_spare(spare_key(name, dme_name, defs, server_cvars), dme) if od_only else (drop_spare(), None)
    if spare:
        s["scene_od_server"], port, slog = spare["pid"], spare["port"], Path(spare["log"])
        Path(spare["go"]).write_text("go", "utf-8")
        ready = "test start: world started"
    else:
        port, topic, slog = next(x for x in SCENE_PORTS if x[0] != busy)
        s["scene_od_server"] = spawn([str(OD / "bin/Content.Server/OpenDreamServer.exe"),
                                      *LOCAL_ONLY, *scene_net(port, topic),
                                      # the json of the dme compiled (--dme), not always scene.json
                                      "--cvar", f"opendream.json_path={dme.with_suffix('.json')}", *server_cvars],
                                     slog, d)
        ready = r"-> Ready"
    s.update(scene_od_port=port, scene_od_server_log=str(slog))
    if not od_only:
        s[PREFIX + "by_server"] = spawn([str(BYOND / "dreamdaemon.exe"), dmb, str(by_port), "-trusted", "-invisible"],
                                     OUT / f"{PREFIX}by_server.log", d)
    save(s)
    wait_log(slog, ready, 120, s["scene_od_server"])
    SUB["spare_used"] = 1 if spare else 0
    lap("server")

    client_log = OUT / "scene_od_client.log"
    log_from = client_log.stat().st_size if reuse and client_log.exists() else 0
    if reuse and not reconnect_client(reuse, w, h, s):
        reuse, log_from = None, 0
        s = load()
    if not reuse:
        def saved(pid):
            s.update(scene_od_client=pid, scene_od_client_cvars=scene_client_cvars(a))
            save(s)
        spawn_client([str(OD / "bin/Content.Client/OpenDreamClient.exe"), "--connect", "--connect-address",
                      f"udp://127.0.0.1:{port}", "--cvar", "opendream.debug_renderperf=true",
                      *NO_FILE_LOG, *scene_client_cvars(a)], client_log, d, 180, saved)
        if not od_only:
            wait_by_port(by_port, s[PREFIX + "by_server"])
            s[PREFIX + "by_client"] = spawn([str(BYOND / "dreamseeker.exe"), f"byond://127.0.0.1:{by_port}"], OUT / f"{PREFIX}by_client.log", d)
            save(s)
        for e, pid in engines("od" if od_only else "both"):
            for _ in range(60):
                try:
                    out = ps("place", pid, "-W", w, "-H", h, "-X", 0 if e == "od" else w, "-Y", 0)
                    print(e, out)
                    m = re.search(r"outer=(\d+)x(\d+) client=(\d+)x(\d+)", out)
                    if e == "od" and m:
                        # The frame around the client area: a reused client is sized through the probe
                        s = load()
                        s["scene_od_frame"] = [int(m[1]) - int(m[3]), int(m[2]) - int(m[4])]
                        save(s)
                    break
                except SystemExit:
                    time.sleep(1)
    lap("client")
    time.sleep(settle)
    lap("settle")
    if "--no-shot" not in a:
        cmd_shot([name + "".join("_" + x for x in defs), "od" if od_only else "both"])
    lap("shot")
    with open(client_log, "rb") as f:
        f.seek(log_from)
        client_text = f.read().decode("utf-8", "replace")
    errs = [l for l in client_text.splitlines() if "[ERRO]" in l]
    errs += [l for l in slog.read_text(encoding="utf-8", errors="replace").splitlines() if "[ERRO]" in l or "Exception" in l]
    if errs:
        print("OD errors:\n  " + "\n  ".join(errs[:15]))
    lap("errs")
    tm.pop("t")
    tm.update({"sub_" + k: v for k, v in SUB.items()})
    print("ODH-TIMING " + json.dumps({k: round(v, 3) for k, v in tm.items()}), flush=True)


def scene_net(port, topic):
    """Server cvars of a scene server on this port. Its own engine log file name: two servers that start in the
    same second (scene-prestart) took the same bin/Content.Server/logs name, and the second died at start."""
    return ["--cvar", f"net.port={port}", "--cvar", f"opendream.topic_port={topic}",
            "--cvar", f"log.format=log_%(date)s-T%(time)s_{port}.txt"]


def spare_key(name, dme_name, defs, server_cvars):
    return json.dumps([name, dme_name, defs, server_cvars])


def drop_spare():
    try:
        sp = json.loads(SPARE.read_text("utf-8"))
    except (OSError, ValueError):
        return
    SPARE.unlink(missing_ok=True)
    if alive(sp.get("pid")):
        kill(sp["pid"])


def take_spare(key, dme):
    """(the held server scene-prestart started for this scene: same name, dme, defines, server cvars, and the json
    not compiled again since; or None, the port of a spare kept for another scene; or None)"""
    try:
        sp = json.loads(SPARE.read_text("utf-8"))
    except (OSError, ValueError):
        return None, None
    if not alive(sp["pid"]):
        SPARE.unlink(missing_ok=True)
        return None, None
    if sp["key"] != key:  # for a later scene start (a case with two scenes): keep it, and keep off its port
        return None, sp["port"]
    js = dme.with_suffix(".json")
    if js.exists() and js.stat().st_mtime == sp["json_mtime"]:
        SPARE.unlink(missing_ok=True)
        return sp, None
    drop_spare()
    return None, None


def cmd_scene_prestart(a):
    """scene-prestart <the args of a scene --od-only command>: start that scene's server now, on the scene port the
    running scene does not use. It loads the json and waits (opendream.test_start_file): no DM code runs until
    odh.py scene with the same scene takes it. Only for a scene compiled already with these defines."""
    if "--od-only" not in a or safestart.free_gb() < safestart.FLOOR_GB["scene"]:
        return
    name = a[0]
    defs = [x for i, x in enumerate(a) if i > 0 and a[i - 1] == "-D"]
    server_cvars = sum((["--cvar", a[i + 1]] for i, x in enumerate(a) if x == "--server-cvar"), [])
    dme_name = a[a.index("--dme") + 1] if "--dme" in a else "scene.dme"
    d = SCENES / name
    dme = d / dme_name
    if not dme.exists() or not scene_compiled(dme, defs)[0]:
        print("scene-prestart: not compiled, no prestart")
        return
    drop_spare()
    import shutil
    cur = load().get("scene_od_port", SCENE_OD_PORT)
    port, topic, log = next(x for x in SCENE_PORTS if x[0] != cur)
    js = dme.with_suffix(".json")
    # A copy: a compile of this scene with other defines while the server starts must not change what it loads
    copy = dme.with_name(dme.stem + f".prestart{port}.json")
    mtime = js.stat().st_mtime
    shutil.copyfile(js, copy)
    go = OUT / f"scene_go_{port}.txt"
    go.unlink(missing_ok=True)
    pid = spawn([str(OD / "bin/Content.Server/OpenDreamServer.exe"),
                 *LOCAL_ONLY, *scene_net(port, topic),
                 "--cvar", f"opendream.json_path={copy}", "--cvar", f"opendream.test_start_file={go}", *server_cvars],
                log, d)
    write_state(SPARE, {"key": spare_key(name, dme_name, defs, server_cvars), "pid": pid, "port": port,
                        "log": str(log), "go": str(go), "json_mtime": mtime}, indent=None)
    print(f"scene-prestart: {name} server pid={pid} port={port}")


def scene_compiled(dme, defs):
    """(True when dme's json is up to date for these defines (fingerprint.py), a function that records the
    fingerprint after a compile). A compile of a scene costs 0.3-0.7 s."""
    fresh, _, record = od_fresh(dme, defs)
    return fresh, record


def reuse_client(a):
    """--reuse (with --od-only): keep the running scene client if it has the same cvars, and let it leave its server
    through the test probe (its cvars must set opendream.test_probe_dir). A client start costs about 4 s a scene.
    Gives the probe, or None for a new client."""
    if "--reuse" not in a or "--od-only" not in a:
        return None
    if safestart.free_gb() < safestart.FLOOR_GB["scene"]:  # its memory back first: other shards wait for theirs too
        return None
    s = load()
    name = next((v.split("=", 1)[1] for v in cvars(a)[1::2] if v.startswith("opendream.test_probe_dir=")), None)
    if not name or s.get("scene_od_client_cvars") != scene_client_cvars(a) or not s.get("scene_od_frame") \
            or not alive(s.get("scene_od_client")):
        return None
    sys.path.insert(0, str(HERE))
    from probe import Probe, ProbeError, USER_DATA
    # input()/alert() windows of the last scene stay open when the client joins another server (MISC-16): a
    # client with one open is not reused, so the next case does not find it
    prompts = next((v.split("=", 1)[1] for v in cvars(a)[1::2] if v.startswith("opendream.test_prompt_dir=")), None)
    if prompts:
        try:
            if json.loads((USER_DATA / prompts / "prompts.json").read_text("utf-8")).get("prompts"):
                SUB["reuse_refused_prompts"] = 1
                return None
        except (OSError, ValueError):
            pass
    p = Probe(name)
    try:
        p.send("disconnect")
    except ProbeError:
        return None
    # The last case's client options (performance display, smooth rotations, volume ...), the cvars it set through the
    # probe and the bug report note go: each case starts as with a new client (MISC-51 follow-up)
    try:
        r = p.send("resetclient")
        if r.get("changed") or r.get("note_closed") or r.get("cvars") or r.get("switches"):
            SUB["reuse_reset"] = 1
    except ProbeError:
        pass  # an older client: no such verb
    return p


def reconnect_client(p, w, h, s):
    """The reused client joins the new scene server, draws a few frames, and takes the window size. False: it was
    stopped, as it draws nothing after Windows took a monitor away"""
    from probe import ProbeError
    t0 = time.time()
    deadline = time.time() + 120
    asked = False
    while True:
        try:
            p.send("connect", s.get("scene_od_port", SCENE_OD_PORT))
            break
        except ProbeError as e:
            if asked and str(e).startswith("still"):  # an earlier connect was taken, its reply came too late
                break
            asked = asked or str(e).startswith("no reply")
            if time.time() > deadline or p.client_runs() is False:
                raise SystemExit(f"reused client did not connect: {e}\n{log_end(OUT / 'scene_od_client.log')}")
            time.sleep(0.1)
    SUB["rc_connect"] = time.time() - t0
    in_game = None
    while True:
        st = p.send("status")
        if st["runlevel"] == "InGame" and in_game is None:
            in_game = time.time()
            SUB["rc_ingame"] = in_game - t0
        if st["runlevel"] == "InGame" and st["frames"] >= 5:
            SUB["rc_frames"] = time.time() - in_game
            break
        log = OUT / "scene_od_client.log"
        if in_game and time.time() - in_game > 10 and not st["frames"] and "EventMonitor" in log.read_text("utf-8", "replace"):
            print("client replaced: it draws nothing since the monitors changed")
            cmd_stop(["scene-client"])
            return False
        if time.time() > deadline:
            raise SystemExit(f"reused client did not reach the scene: {st['runlevel']}, {st['frames']} frames, "
                             f"{st.get('menu_message')}\n{log_end(OUT / 'scene_od_client.log')}")
        time.sleep(0.05)
    fw, fh = s["scene_od_frame"]
    p.send("size", w - fw, h - fh)
    return True


def cmd_bench(a):
    """bench [scene=bench]: run a results-writing scene headless on each engine in turn (never both at once,
    so neither steals CPU from the other) and print per-operation costs side by side."""
    name = a[0] if a else "bench"
    d = SCENES / name
    cmd_stop(["scene"])
    for f in d.glob("results_*.txt"):
        f.unlink()
    r = subprocess.run([str(OD / "bin/DMCompiler/DMCompiler.exe"), "--suppress-unimplemented", "scene.dme"], cwd=d, capture_output=True, text=True)
    if r.returncode:
        raise SystemExit("OD compile failed:\n" + r.stdout[-3000:])
    r = subprocess.run([str(BYOND / "dm.exe"), "scene.dme"], cwd=d, capture_output=True, text=True)
    if not re.search(r"\b0 errors", r.stdout):
        raise SystemExit("BYOND compile failed:\n" + r.stdout[-3000:])

    runs = {
        "byond": ([str(BYOND / "dreamdaemon.exe"), "scene.dmb", str(SCENE_BY_PORT), "-trusted", "-invisible"], "scene_by_server"),
        "od": ([str(OD / "bin/Content.Server/OpenDreamServer.exe"), *LOCAL_ONLY, "--cvar", f"net.port={SCENE_OD_PORT}",
                "--cvar", f"opendream.topic_port={SCENE_OD_TOPIC}", "--cvar", f"opendream.json_path={d / 'scene.json'}"], "scene_od_server"),
    }
    for engine, (args, key) in runs.items():
        pid = spawn(args, OUT / f"bench_{engine}.log", d)
        s = load(); s[key] = pid; save(s)
        t0 = time.time()
        while not (d / f"results_{engine}.txt").exists():
            if time.time() - t0 > 600 or not alive(pid):
                raise SystemExit(f"{engine} produced no results; see {OUT / f'bench_{engine}.log'}")
            time.sleep(1)
        time.sleep(1)
        cmd_stop(["scene"])
        print(f"{engine}: done in {time.time() - t0:.0f}s")

    res = {e: dict(l.split("\t") for l in (d / f"results_{e}.txt").read_text().splitlines() if "\t" in l) for e in runs}
    print(f"\n{'operation':28} {'BYOND us':>10} {'OD us':>10} {'OD/BYOND':>9}")
    for op, by in res["byond"].items():
        od = res["od"].get(op)
        b, o = float(by), float(od) if od else float("nan")
        ratio = o / b if b else float("inf")
        flag = "  <-- slower" if ratio > 2 else ""
        print(f"{op:28} {b:10.3f} {o:10.3f} {ratio:9.2f}{flag}")


def cmd_parity(a):
    """parity <suite> [--od-only] [--build-only] ...: builtin parity suite, see parity/README.md"""
    subprocess.run([sys.executable, "-I", str(HERE / "parity" / "run.py"), *a])


def game_defines(game):
    """Defines the game's own build tool gives: TGMC's (and /tg/'s) tools/build defines CBT, and MAP_SWITCH() takes
    the map editor's value without it (open space was "transparent", not "pure_white": black holes). /tg/'s is
    build.ts since 2025-06: with no CBT its consoles took map_previews.dmi and drew its "" ERROR state (TG-52)"""
    for name in ("build.js", "build.ts"):
        build = game / "tools" / "build" / name
        if build.exists() and re.search(r"""defines:\s*\[[^\]]*['"]CBT['"]""", build.read_text("utf-8", "replace")):
            return ["CBT"]
    return []


def compiled_with(out, defs):
    """True when out (a .json or .dmb) was made with these defines; records them for next time"""
    mark = out.with_name(out.name + ".defines")
    want = " ".join(defs)
    same = out.exists() and mark.exists() and mark.read_text("utf-8") == want
    return same, lambda: mark.write_text(want, "utf-8")


def newest_dm(game):
    t = 0.0
    for root, dirs, files in os.walk(game):
        dirs[:] = [d for d in dirs if not d.startswith(".") and d not in ("data", "node_modules", "tgui", "tools")]
        for f in files:
            if f.endswith((".dm", ".dme", ".dmm", ".dmf")):
                t = max(t, os.stat(os.path.join(root, f)).st_mtime)
    return t


def cmd_play(a):
    """play <game_dir> [--dme X.dme] [--by] [--no-build] [--recompile] [--detach] [--follow]: one command to play a game on OD.
    Builds OD and compiles the DM when stale, stops the last harness game, starts server and client.
    --by also runs it on BYOND, side by side."""
    game = Path(a[0]).resolve()
    dme = game / opt_arg(a, "--dme", next(game.glob("*.dme")).name)
    js = dme.with_suffix(".json")
    if "--no-build" not in a:
        sys.path.insert(0, str(HERE))
        import gate
        if not gate.build(["compiler", "server", "client"]):
            raise SystemExit("OD build failed")
    defs = game_defines(game)
    d_args = sum((["-D", d] for d in defs), [])
    fresh, why, record = od_fresh(dme, defs)
    if "--recompile" in a or not fresh:
        print(f"compiling {dme.name} with OD{' (' + ' '.join(defs) + ')' if defs else ''}"
              f" ({why or '--recompile'})...", flush=True)
        if cmd_compile_od([str(game), dme.name, *d_args]) or not js.exists():
            raise SystemExit("OD compile failed")
        record()
    by = "--by" in a
    cmd_stop(["game" if by else "od"])
    if by:
        dmb = dme.with_suffix(".dmb")
        same_by, mark_by = compiled_with(dmb, defs)
        if not same_by or not dmb.exists() or dmb.stat().st_mtime < newest_dm(game):
            print(f"compiling {dme.name} with BYOND...", flush=True)
            cmd_compile_by([str(game), dme.name, *d_args])
            mark_by()
        cmd_by_server([str(game), dmb.name])
    # The client starts when the server takes connections, as a player joins a BYOND server while the game
    # starts. No wait for a line of the game: only some games print "Initializations complete".
    follow = "--follow" in a or ("--detach" not in a and sys.stdout and sys.stdout.isatty())
    if follow:
        print("--- server log; Ctrl+C stops the server and the client ---", flush=True)
    try:
        cmd_od_server([str(game), "--json", js.name, "--wait", "-> Ready", *(["--echo"] if follow else []),
                       *sum((["--cvar", a[i + 1]] for i, x in enumerate(a) if x == "--server-cvar"), [])])
        cmd_od_client([str(game), *cvars(a), *(["--plain"] if "--plain" in a else [])])
    except (SystemExit, KeyboardInterrupt):
        cmd_stop(["game" if by else "od"])  # no server stays behind a start that failed
        raise
    if by:
        cmd_by_client([])
        cmd_place(["both"])
    # In a terminal, play stays with the server: its log is shown here, and Ctrl+C stops the game.
    # --detach, or output that is not a terminal (a script, a test): return at once, as before. --follow: always.
    if follow:
        follow_server()


def follow_server():
    """Print each new line of the OD server's log, until the server ends or Ctrl+C;
    then stop the game this harness slot started (server and clients)."""
    s = load()
    pid, log = s.get("od_server"), Path(s.get("od_server_log") or OUT / "od_server.log")
    try:
        with open(log, "rb") as f:
            f.seek(ECHO_POS)
            f = io.TextIOWrapper(f, encoding="utf-8", errors="replace")
            checked = time.time()
            while True:
                line = f.readline()
                if line:
                    sys.stdout.write(line)
                    continue
                sys.stdout.flush()
                time.sleep(0.2)
                if time.time() - checked > 2:  # tasklist costs 0.2 s
                    checked = time.time()
                    if not alive(pid):
                        sys.stdout.write(f.read())
                        print("--- the server has ended ---")
                        break
    except KeyboardInterrupt:
        print("\n--- stopping the game ---")
    cmd_stop(["game"])


def opt_arg(a, name, default=None):
    return a[a.index(name) + 1] if name in a else default


def cmd_stop(a, keep_spare=False):
    which = a[0] if a else "all"
    if which in ("scene", "all") and not keep_spare:
        drop_spare()
    s = load()
    keys = {"od": ["od_client", "od_client2", "od_server"], "by": ["by_client", "by_server"],
            "scene": ["scene_od_client", "scene_od_server", "scene_by_client", "scene_by_server"],
            "scene-side": [k for k in s if re.fullmatch(r"scene\d+_by_(client|server)", k)],
            "scene-client": ["scene_od_client"],
            "scene-servers": ["scene_od_server", "scene_by_server", "scene_by_client"],
            "od-client": ["od_client"], "od-client2": ["od_client2"], "od-server": ["od_server"], "by-client": ["by_client"], "by-server": ["by_server"]}
    keys["game"] = keys["od"] + keys["by"]
    # all: the scene processes too (a --reuse scene client stays after its case)
    keys["all"] = keys["game"] + keys["scene"] + keys["scene-side"]
    if which not in keys:
        raise SystemExit(f"stop: unknown {which!r}; one of {', '.join(keys)}")
    for k in keys[which]:
        t0 = time.time()
        if alive(s.get(k)):
            SUB[f"stop_alive_{k}"] = time.time() - t0
            kill(s[k])
            SUB[f"stop_kill_{k}"] = time.time() - t0
            print(f"killed {k} {s[k]}")
        s.pop(k, None)
    save(s)
    roundlock.free_stale()


def cmd_status(a):
    for k, v in load().items():
        print(f"{k:16} {v}  {'(alive)' if isinstance(v, int) and alive(v) else ''}")


if __name__ == "__main__":
    if len(sys.argv) < 2 or sys.argv[1] in ("-h", "--help"):
        print(__doc__)
        sys.exit(0)
    argv = sys.argv[2:]
    if "--scene" in argv:
        argv.remove("--scene")
        PREFIX = "scene_"
        # --scene --by-port N: the BYOND side copy started with that port
        if "--by-port" in argv and sys.argv[1] != "scene":
            i = argv.index("--by-port")
            PREFIX = f"scene{argv[i + 1]}_"
            del argv[i:i + 2]
    if "--title" in argv:
        i = argv.index("--title")
        TITLE = argv[i + 1]
        del argv[i:i + 2]
    fn = globals().get("cmd_" + sys.argv[1].replace("-", "_"))
    if not fn:
        raise SystemExit(f"unknown command {sys.argv[1]}\n{__doc__}")
    fn(argv)
