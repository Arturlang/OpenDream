"""Client cases of the embedded browser and the game thread (scenes/cefthread, PERF-19: CEF on its own thread).

cefthread: on one client - the page timer keeps its rate with the game thread idle and while it is busy (a 40 ms
    stall 15 times); keys to the focused page arrive (10 key downs, latency from the probe's send to the page's
    keydown handler: median 60 ms or less, worst 250 ms or less); 20 page-to-game topic navigations arrive at the
    server all and in order; a winset and a winget from the page (winget gives the set colour back to the page); 20
    resizes of the control while it paints (paints go on, the client lives); a popup made and closed 15 times (the
    client lives; browser processes no more than the known 2 a closed popup).
cefquit: shutdown with a page whose script never returns and a page that never finishes loading: the client exits
    within 15 s and leaves no browser process.
cefhelper: starts the browser helper after its client has exited, it has to exit without a crash (no scene).
"""
import ctypes, json, os, re, statistics, subprocess, sys, time
from ctypes import wintypes as w
from pathlib import Path

HERE = Path(__file__).resolve().parent


class PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [("dwSize", w.DWORD), ("cntUsage", w.DWORD), ("th32ProcessID", w.DWORD),
                ("th32DefaultHeapID", ctypes.c_void_p), ("th32ModuleID", w.DWORD), ("cntThreads", w.DWORD),
                ("th32ParentProcessID", w.DWORD), ("pcPriClassBase", w.LONG), ("dwFlags", w.DWORD),
                ("szExeFile", w.WCHAR * 260)]


def children(pid):
    """(pid, exe) of the processes whose parent is pid"""
    k32 = ctypes.WinDLL("kernel32")
    k32.CreateToolhelp32Snapshot.restype = w.HANDLE
    snap = k32.CreateToolhelp32Snapshot(2, 0)
    e = PROCESSENTRY32W()
    e.dwSize = ctypes.sizeof(e)
    out = []
    ok = k32.Process32FirstW(snap, ctypes.byref(e))
    while ok:
        if e.th32ParentProcessID == pid:
            out.append((e.th32ProcessID, e.szExeFile))
        ok = k32.Process32NextW(snap, ctypes.byref(e))
    k32.CloseHandle(snap)
    return out


def alive(pid):
    k32 = ctypes.WinDLL("kernel32")
    h = k32.OpenProcess(0x1000, False, pid)
    if not h:
        return False
    code = w.DWORD()
    k32.GetExitCodeProcess(h, ctypes.byref(code))
    k32.CloseHandle(h)
    return code.value == 259  # STILL_ACTIVE


def client_pid(scene_state):
    return scene_state().get("scene_od_client")


def replies(p, store):
    for r in p.send("jsreplies")["replies"]:
        store.append((time.time(), str(r)))
    return store


def wait_log(server_log, start, text, timeout):
    end = time.time() + timeout
    while time.time() < end:
        log = server_log()
        if log.exists():
            with open(log, "rb") as f:
                f.seek(start)
                got = f.read().decode("utf-8", "replace")
            if text in got:
                return got
        time.sleep(0.05)
    return None


def log_size(server_log):
    log = server_log()
    return log.stat().st_size if log.exists() else 0


def ticks(store, since):
    """(page time ms, tick number) of the timer reports after since"""
    out = []
    for t, r in store:
        m = re.search(r"tick (\d+) (\d+)", r)
        if m and t >= since:
            out.append((int(m[2]), int(m[1])))
    return out


def tick_rate(rows):
    if len(rows) < 2:
        return 0.0
    rows.sort()
    return (rows[-1][1] - rows[0][1]) / max(1e-9, (rows[-1][0] - rows[0][0]) / 1000)


def run_cefthread(case, golden, odh, Probe, ProbeError, server_log, scene_state):
    p = Probe("odprobe", timeout=20)
    odh("scene", "cefthread", 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, store = [], []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        # CEFTHREAD_GUARDS=off: the browser handlers' game work runs on the browser's thread (shows the case fails)
        g = p.send("cefguards", os.environ.get("CEFTHREAD_GUARDS", "on"))
        print(f"  {case}: browser on its own thread {g.get('threaded')}, guards off {g.get('guards_off')}")
        end = time.time() + 15
        while time.time() < end and not ticks(replies(p, store), 0):
            time.sleep(0.2)
        if not ticks(store, 0):
            return [f"{case}: the page's timer never reported"]

        # 1. Timer rate, idle and with the game thread busy
        t0 = time.time()
        time.sleep(2.5)
        idle = tick_rate(ticks(replies(p, store), t0))
        t1 = time.time()
        for _ in range(15):
            p.send("busy", 40)
            time.sleep(0.1)
        busy = tick_rate(ticks(replies(p, store), t1))
        print(f"  {case}: page timer {idle:.1f} ticks a second idle, {busy:.1f} with the game thread busy (50 wanted)")
        if idle < 35 or busy < 35:
            fails.append(f"{case}: page timer {idle:.1f} / {busy:.1f} ticks a second idle / busy, want 35 or more")

        # 2. Keys to the focused page
        start = log_size(server_log)
        p.command("focuspage")
        wait_log(server_log, start, "FOCUSPAGE", 5)
        end = time.time() + 5
        while time.time() < end and (p.focus().get("focus") or "") != "mainwindow.pagebrowser":
            time.sleep(0.1)
        lat = []
        for i in range(10):
            sent = time.time() * 1000
            p.send("keydown", "A")
            p.send("keyup", "A")
            got = None
            end = time.time() + 2
            while time.time() < end and got is None:
                for t, r in replies(p, []):
                    m = re.search(r"key 65 (\d+)", r)
                    if m:
                        got = int(m[1])
                    store.append((t, r))
                time.sleep(0.01)
            lat.append(None if got is None else got - sent)
            time.sleep(0.05)
        arrived = [x for x in lat if x is not None]
        print(f"  {case}: keys to the page: {len(arrived)} of 10 arrived, latency ms {[round(x) for x in arrived]}")
        if len(arrived) < 10:
            fails.append(f"{case}: {10 - len(arrived)} of 10 keys did not reach the page")
        elif statistics.median(arrived) > 60 or max(arrived) > 250:
            fails.append(f"{case}: key latency median {statistics.median(arrived):.0f} ms, worst {max(arrived):.0f} ms, "
                         f"want 60 / 250 or less")

        # 2b. A click into the page's text box (the page's mousedown; CEF asks for text input and a cursor: handler
        # work for the game thread)
        clicked = None
        for _ in range(2):
            p.send("mouseat", "pagebrowser", 50, 147, "left")
            end = time.time() + 2
            while time.time() < end and clicked is None:
                for t, r in replies(p, []):
                    if "click" in r:
                        clicked = r
                    store.append((t, r))
                time.sleep(0.02)
            if clicked:
                break
        print(f"  {case}: click into the page: {clicked}")
        if clicked is None:
            fails.append(f"{case}: a click into the page did not reach it")

        # 3. Topic navigations from the page, all and in order
        start = log_size(server_log)
        p.send("js", "pagebrowser", "navs(20)")
        got = wait_log(server_log, start, "NAVTEST 20", 10) or ""
        nums = [int(x) for x in re.findall(r"NAVTEST (\d+)", got)]
        print(f"  {case}: page topics at the server: {nums}")
        if nums != list(range(1, 21)):
            fails.append(f"{case}: page topics came as {nums}, want 1..20 in order")

        # 3b. Relative topic links: the before-browse handler, not the page shim, takes these
        start = log_size(server_log)
        p.send("js", "pagebrowser", "relnavs(10)")
        got = wait_log(server_log, start, "NAVREL 10", 10) or ""
        nums = [int(x) for x in re.findall(r"NAVREL (\d+)", got)]
        print(f"  {case}: relative page topics at the server: {nums}")
        if nums != list(range(1, 11)):
            fails.append(f"{case}: relative page topics came as {nums}, want 1..10 in order")

        # 4. winset and winget from the page
        p.send("js", "pagebrowser", "ww()")
        wg = None
        end = time.time() + 5
        while time.time() < end and wg is None:
            for t, r in replies(p, []):
                if "winget" in r:
                    wg = r
                store.append((t, r))
            time.sleep(0.05)
        print(f"  {case}: winget from the page: {wg}")
        if wg is None or "123456" not in wg.lower():
            fails.append(f"{case}: the page's winget gave {wg}, want the colour #123456 it set")

        # 5. Resizes while the page paints
        def paints():
            return {b["name"]: b["paints"] for b in p.send("browsers")["browsers"]}.get("pagebrowser", 0)

        a = paints()
        start = log_size(server_log)
        p.command("resizes 20")
        done = wait_log(server_log, start, "RESIZES done", 15)
        time.sleep(0.5)
        b = paints()
        print(f"  {case}: resizes {'done' if done else 'NOT done'}, paints in that time {b - a}")
        if not done or b - a < 20:
            fails.append(f"{case}: 20 resizes: {'done' if done else 'not done'}, {b - a} paints (want 20 or more)")

        # 6. A popup made and closed 15 times
        pid = client_pid(scene_state)
        before = len([c for c in children(pid) if "WebView" in c[1]]) if pid else 0
        start = log_size(server_log)
        p.command("popups 15")
        done = wait_log(server_log, start, "POPUPS done", 20)
        end = time.time() + 10
        after = 0
        while time.time() < end:
            after = len([c for c in children(pid) if "WebView" in c[1]]) if pid else 0
            if after <= before + 2 * 15:
                break
            time.sleep(0.5)
        print(f"  {case}: popups made and closed 15 times: {'done' if done else 'NOT done'}; browser processes "
              f"{before} before, {after} after")
        if not done:
            fails.append(f"{case}: popups made and closed 15 times did not finish")
        # Known (2026-12-17, single-thread path too): each closed popup keeps 2 browser processes (its window is kept
        # hidden with an about:blank page, see ControlBrowser.ShutdownBrowser). The case holds that level.
        if after > before + 2 * 15:
            fails.append(f"{case}: browser processes {before} before 15 popups, {after} after (more than 2 a popup)")
        if pid and not alive(pid):
            fails.append(f"{case}: the client died")

        # 7. All game work of the browser's handlers ran on the game thread
        off = p.send("cefguards", "get").get("off_thread", 0)
        print(f"  {case}: browser handler work off the game thread: {off}")
        if off:
            fails.append(f"{case}: {off} pieces of the browser handlers' game work ran off the game thread")
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]
    return fails


def run_cefhelper(case, golden):
    """The browser helper must not crash with a .NET exception if its client has exited or can't be watched"""
    exe = HERE.parents[2] / "bin" / "Content.Client" / "Robust.Client.WebView.exe"
    gone = subprocess.Popen([sys.executable, "--version"], stdout=subprocess.DEVNULL)
    gone.wait()
    fails = []
    for what, pid, want in (("client gone", gone.pid, 0), ("client can't be read", 4, 0xFFFFFFFF)):
        env = dict(os.environ, ROBUST_CEF_BROWSER_PROCESS_ID=str(pid), ROBUST_CEF_BROWSER_PROCESS_MODULE="x")
        r = subprocess.run([exe], env=env, capture_output=True, timeout=30)
        code = r.returncode & 0xFFFFFFFF
        print(f"  {case}: {what}: exit code {code:#x}")
        # CEF itself returns -1 when it's started without a process type
        if code != want or b"Unhandled exception" in r.stderr:
            fails.append(f"{case}: {what}: exit code {code:#x}, want {want:#x}: {r.stderr[:200]!r}")
    return fails


def run_cefquit(case, golden, odh, Probe, ProbeError, server_log, scene_state):
    p = Probe("odprobe", timeout=20)
    odh("scene", "cefthread", 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        start = log_size(server_log)
        p.command("busypage")
        p.command("hangpage")
        wait_log(server_log, start, "HANGPAGE", 5)
        time.sleep(1.5)  # The busy page's script starts after 300 ms; the hanging page waits on its image
        pid = client_pid(scene_state)
        # Browser processes only: a parent id can be one a dead process had (grep.exe was counted once)
        kids = [k for k in children(pid) if "WebView" in k[1]]
        t0 = time.time()
        try:
            p.send("quit")
        except ProbeError:
            pass
        while time.time() - t0 < 15 and alive(pid):
            time.sleep(0.1)
        took = time.time() - t0
        left = [k for k in kids if alive(k[0])]
        print(f"  {case}: client exit {'after %.1f s' % took if not alive(pid) else 'NOT within 15 s'}; "
              f"browser processes left {len(left)} of {len(kids)}")
        if alive(pid):
            fails.append(f"{case}: the client did not exit within 15 s of quit (busy page, page still loading)")
        else:
            end = time.time() + 5
            while time.time() < end and any(alive(k[0]) for k in kids):
                time.sleep(0.1)
            left = [k for k in kids if alive(k[0])]
            if left:
                fails.append(f"{case}: {len(left)} browser processes left after the client exit: {left}")
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]
    finally:
        odh("stop", "scene")
    return fails
