"""Round restarts (user 2026-12-18: "restarts in OD completely close the game"): scenes/reboot."""
import re
import time


def _wait(pred, secs):
    end = time.time() + secs
    while time.time() < end:
        if pred():
            return True
        time.sleep(0.2)
    return pred()


def run_reboot(case, golden, odh, Probe, ProbeError, server_log, state):
    """world.Reboot(0), then world.Reboot(1): the server process the harness started stays (its host starts the
    world again on the same port), the same client joins again by itself with the same key, the world is new
    (a var set before is at its initial value), the skin window made by winclone() before is gone, and the reboot
    reason reaches /world/Reboot(). Before: world.Reboot() ended the server process and the client sat in its main
    menu."""
    p = Probe("odprobe", timeout=15)
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    fails = []
    try:
        p.wait_ready()
        st = state()
        server_pid, client_pid = st.get("scene_od_server"), st.get("scene_od_client")
        start = log.stat().st_size

        def text():
            return log.read_bytes()[start:].decode("utf-8", "replace")

        p.command("setvar 42")
        p.command("openwin")
        if not _wait(lambda: "REBOOT window opened" in text() and "REBOOT counter set 42" in text(), 5):
            return [f"{case}: setvar/openwin did not run"]
        shown = p.winget("rebootwin", "is-visible")
        _wait(lambda: any(x.get("name") == "rebootpop" for x in p.popups()), 5)
        popups_before = [x.get("name") for x in p.popups()]
        for n, reason in enumerate((0, 1), 1):
            connects = p.send("status").get("connects", 0)
            mark = log.stat().st_size if log.exists() else 0
            p.command(f"reboot {reason}")
            back = _wait(lambda: p.send("status").get("connects", 0) > connects and
                         p.send("status").get("runlevel") == "InGame", 30)
            after = log.read_bytes()[mark:].decode("utf-8", "replace") if log.exists() else ""
            print(f"  {case}: reboot {n} (reason {reason}): back {back}, server {server_pid} alive "
                  f"{odh_alive(odh, server_pid)}, client alive {odh_alive(odh, client_pid)}")
            if not back:
                fails.append(f"{case}: reboot {n}: the client is not back in the world in 30 s")
                break
            if f"REBOOT world reboot reason={reason}" not in after:
                fails.append(f"{case}: reboot {n}: /world/Reboot() did not get reason {reason}")
            if not re.search(r"REBOOT login \S+ counter=7", after):
                fails.append(f"{case}: reboot {n}: no new login with counter 7 (a new world) in the log")
            if not odh_alive(odh, server_pid):
                fails.append(f"{case}: reboot {n}: the server process the harness started ended")
            if not odh_alive(odh, client_pid):
                fails.append(f"{case}: reboot {n}: the client process ended")
        if not fails:
            gone = p.winget("rebootwin", "is-visible")
            popups_after = [x.get("name") for x in p.popups()]
            print(f"  {case}: rebootwin is-visible before {shown!r}, after {gone!r}; browse() popups before "
                  f"{popups_before}, after {popups_after}")
            if "rebootpop" not in popups_before:
                fails.append(f"{case}: the browse() popup was not open before the reboot")
            if "rebootpop" in popups_after:
                fails.append(f"{case}: the old world's browse() popup is still open after the reboot")
            # Nothing of the reconnect screen or of a disconnect text is left over the game
            ui = [l.split(" vis=")[0].strip() for l in p.send("ui")["tree"]
                  if "Window" in l.split(" vis=")[0] and "vis=True" in l]
            extra = [w for w in ui if w not in ("WindowRoot MainWindowRoot", "BoxContainer MainWindow",
                                                "LayoutContainer WindowRoot")]
            msg = p.send("status").get("menu_message")
            if extra or msg:
                fails.append(f"{case}: after the rejoin, windows {extra} and menu text {msg!r} are left over the game")
            if shown != "true":
                fails.append(f"{case}: the cloned window was not shown before the reboot ({shown!r})")
            if gone == "true":
                fails.append(f"{case}: the old world's cloned window is still shown after the reboot")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_rebootstop(case, golden, odh, Probe, ProbeError, server_log, state):
    """shutdown(): a real stop. The server process ends and the client does not try to join again (no reconnect
    loop): it stays in its main menu for 8 s with no new connect."""
    p = Probe("odprobe", timeout=15)
    odh("scene", "reboot", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        st = state()
        server_pid, client_pid = st.get("scene_od_server"), st.get("scene_od_client")
        connects = p.send("status").get("connects", 0)
        p.command("stop")
        ended = _wait(lambda: not odh_alive(odh, server_pid), 15)
        time.sleep(8)
        s = p.send("status")
        print(f"  {case}: server ended {ended}, client alive {odh_alive(odh, client_pid)}, runlevel {s.get('runlevel')}, "
              f"connects {s.get('connects')} (was {connects})")
        if not ended:
            fails.append(f"{case}: the server process did not end after shutdown()")
        if s.get("connects", 0) != connects or s.get("runlevel") not in ("Initialize",):
            fails.append(f"{case}: the client tried to join again after shutdown() (runlevel {s.get('runlevel')})")
        if not odh_alive(odh, client_pid):
            fails.append(f"{case}: the client closed")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_watchdogstop(case, golden, odh, Probe, ProbeError, server_log, state):
    """A watchdog (TGS) ends the server through POST /shutdown with its token, at an update or a restart, and starts
    it again: the client must wait for it and try to join again, as after a world.Reboot(). Before: the reason was
    "world was deleted" and the client sat in its main menu."""
    import json
    import socket
    import urllib.request
    from pathlib import Path
    import odh as odh_module  # the harness module, not the case's odh() runner
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        port = s.getsockname()[1]
    p = Probe("odprobe", timeout=15)
    odh("scene", "reboot", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar,
        "--server-cvar", "watchdog.token=odtest", "--server-cvar", "status.enabled=true",
        "--server-cvar", f"status.bind=127.0.0.1:{port}")
    fails = []
    try:
        p.wait_ready()
        server_pid = state().get("scene_od_server")
        connects = p.send("status").get("connects", 0)
        req = urllib.request.Request(f"http://127.0.0.1:{port}/shutdown", method="POST",
                                     data=json.dumps({"Reason": "TGS session termination"}).encode(),
                                     headers={"WatchdogToken": "odtest", "Content-Type": "application/json"})
        with urllib.request.urlopen(req, timeout=10) as r:
            answer = r.status
        ended = _wait(lambda: not odh_alive(odh, server_pid), 15)
        reason = re.findall(r'"reason":"([^"]*)"', server_log().read_bytes().decode("utf-8", "replace"))
        # As the watchdog does: a new server on the same port
        port, topic, log = next(x for x in odh_module.SCENE_PORTS if x[0] == state()["scene_od_port"])
        scene = Path(__file__).parent.parent / "scenes" / "reboot"
        s = odh_module.load()
        s["scene_od_server"] = odh_module.spawn(
            [str(odh_module.OD / "bin/Content.Server/OpenDreamServer.exe"), *odh_module.LOCAL_ONLY,
             *odh_module.scene_net(port, topic), "--cvar", f"opendream.json_path={scene / 'scene.json'}"], log, scene)
        odh_module.save(s)
        back = _wait(lambda: p.send("status").get("connects", 0) > connects and
                     p.send("status").get("runlevel") == "InGame", 30)
        msg = p.send("status").get("menu_message")
        print(f"  {case}: answer {answer}, server ended {ended}, reason {reason}, client back {back}, "
              f"menu text {msg!r}")
        if not ended:
            fails.append(f"{case}: the server did not end after the watchdog's /shutdown")
        if not back:
            fails.append(f"{case}: the client is not back in the world in 30 s (menu text {msg!r})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_sleepoffline(case, golden, server_log):
    """An empty server with world.sleep_offline stands still, but each world topic lets it run on for about 0.1 s, as
    DreamDaemon does (recorded: world.time 5, 6, 7, 8 at topics 2 s apart, no change between them for 25 s). /tg/
    sleeps one tick with sleep_offline on after its init, and wakes at the watchdog's first health check topic.
    Before: the topics ran but the world never moved. Server only, no client."""
    import socket
    import struct
    import subprocess
    import odh as odh_module
    dme = odh_module.SCENES / case / "scene.dme"
    subprocess.run([str(odh_module.OD / "bin/DMCompiler/DMCompiler.exe"), *odh_module.od_compile_args([], dme.name)],
                   cwd=dme.parent, capture_output=True, check=True)
    port, topic, log = odh_module.SCENE_PORTS[0]
    odh_module.cmd_stop(["scene-servers"])
    pid = odh_module.spawn([str(odh_module.OD / "bin/Content.Server/OpenDreamServer.exe"), *odh_module.LOCAL_ONLY,
                            *odh_module.scene_net(port, topic), "--cvar",
                            f"opendream.json_path={dme.with_suffix('.json')}"], log, dme.parent)
    s = odh_module.load()
    s["scene_od_server"] = pid
    odh_module.save(s)

    def ticks():
        q = b"?x\0"
        with socket.create_connection(("127.0.0.1", topic), 5) as c:
            c.settimeout(5)
            c.sendall(b"\x00\x83" + struct.pack(">H", len(q) + 5) + b"\0" * 5 + q)
            return int(c.recv(1000)[5:].rstrip(b"\0").decode().split("=")[1])

    fails = []
    try:
        odh_module.wait_log(log, r"-> Ready", 60, pid)
        ticks()  # the first wake starts the counting loop
        time.sleep(0.6)
        seen = []
        for wait in (0.6, 0.6, 2, 0):
            seen.append(ticks())
            time.sleep(wait)
        steps = [b - a for a, b in zip(seen, seen[1:])]
        print(f"  {case}: ticks at topics {seen}, steps {steps} (want 1-6 each, also after the 2 s wait)")
        if min(steps) < 1:
            fails.append(f"{case}: a topic does not let the sleeping world run on: steps {steps}")
        if max(steps) > 6:
            fails.append(f"{case}: the empty world does not go back to sleep: steps {steps}")
    finally:
        odh_module.cmd_stop(["scene-servers"])
    return fails


def odh_alive(_odh, pid):
    import odh as odh_module  # the harness module (its process checks), not the case's odh() runner
    return bool(pid) and odh_module.alive(pid)


def _processes():
    """{pid: (parent pid, exe name)} of all processes (Windows, toolhelp snapshot)"""
    import ctypes
    from ctypes import wintypes

    class Entry(ctypes.Structure):
        _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD), ("th32ProcessID", wintypes.DWORD),
                    ("th32DefaultHeapID", ctypes.c_size_t), ("th32ModuleID", wintypes.DWORD),
                    ("cntThreads", wintypes.DWORD), ("th32ParentProcessID", wintypes.DWORD),
                    ("pcPriClassBase", ctypes.c_long), ("dwFlags", wintypes.DWORD), ("szExeFile", ctypes.c_wchar * 260)]

    k = ctypes.windll.kernel32
    k.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
    snap = k.CreateToolhelp32Snapshot(2, 0)  # TH32CS_SNAPPROCESS
    out = {}
    e = Entry()
    e.dwSize = ctypes.sizeof(Entry)
    ok = k.Process32FirstW(snap, ctypes.byref(e))
    while ok:
        out[e.th32ProcessID] = (e.th32ParentProcessID, e.szExeFile.lower())
        ok = k.Process32NextW(snap, ctypes.byref(e))
    k.CloseHandle(snap)
    return out


def _visible_windows(pids):
    """Titles of the visible top-level windows of these processes"""
    import ctypes
    from ctypes import wintypes
    u = ctypes.windll.user32
    titles = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def each(hwnd, _):
        pid = wintypes.DWORD()
        u.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if pid.value in pids and u.IsWindowVisible(hwnd):
            buf = ctypes.create_unicode_buffer(256)
            u.GetWindowTextW(hwnd, buf, 256)
            titles.append(f"{pid.value}: {buf.value!r}")
        return True

    u.EnumWindows(each, 0)
    return titles


def run_noconsole(case, golden, odh, Probe, ProbeError, server_log, state):
    """The server started as the harness starts it (DETACHED_PROCESS: no console): its host starts the world as a
    child, which must get no console of its own either (no conhost.exe under it, no visible window of the server
    processes), also the new child after a world.Reboot(). Before: each child got a console, which Windows gave to
    the user's terminal: a window on the desktop for each server start. Its log still has the world's lines."""
    p = Probe("odprobe", timeout=15)
    odh("scene", "reboot", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    fails = []

    def check(when):
        procs = _processes()
        host = state().get("scene_od_server")
        children = [pid for pid, (parent, exe) in procs.items() if parent == host and exe == "opendreamserver.exe"]
        family = {host, *children}
        consoles = [pid for pid, (parent, exe) in procs.items() if parent in family and exe == "conhost.exe"]
        family |= set(consoles)
        windows = _visible_windows(family)
        print(f"  {case} {when}: host {host}, world {children}, conhost {consoles}, windows {windows}")
        if not children:
            fails.append(f"{case} {when}: the host {host} has no world process")
        if consoles:
            fails.append(f"{case} {when}: conhost.exe {consoles} under the server processes (a console of their own)")
        if windows:
            fails.append(f"{case} {when}: visible windows of the server processes: {windows}")
        return children

    try:
        p.wait_ready()
        first = check("start")
        connects = p.send("status").get("connects", 0)
        p.command("reboot 0")
        _wait(lambda: p.send("status").get("connects", 0) > connects and p.send("status").get("runlevel") == "InGame", 30)
        second = check("after reboot")
        if first and second and first == second:
            fails.append(f"{case}: no new world process after the reboot")
        # shell(): its cmd.exe shows no window either (it may have a console with no window)
        p.command("shellwait")
        _wait(lambda: "REBOOT shell start" in log.read_bytes().decode("utf-8", "replace"), 10)
        time.sleep(0.8)
        procs = _processes()
        cmds = [pid for pid, (parent, exe) in procs.items() if parent in second and exe == "cmd.exe"]
        cmd_family = set(cmds) | {pid for pid, (parent, exe) in procs.items() if parent in cmds}
        cmd_windows = _visible_windows(cmd_family)
        done = _wait(lambda: "REBOOT shell done 0" in log.read_bytes().decode("utf-8", "replace"), 15)
        print(f"  {case} shell(): cmd {cmds}, its processes {sorted(cmd_family)}, windows {cmd_windows}, done {done}")
        if not cmds:
            fails.append(f"{case}: shell() started no cmd.exe under the world process")
        if cmd_windows:
            fails.append(f"{case}: shell()'s processes have visible windows: {cmd_windows}")
        if not done:
            fails.append(f"{case}: shell() did not end with 0")
        text = log.read_bytes().decode("utf-8", "replace")
        if text.count("REBOOT world new") < 2:
            fails.append(f"{case}: the server log has {text.count('REBOOT world new')} world starts, want 2")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
