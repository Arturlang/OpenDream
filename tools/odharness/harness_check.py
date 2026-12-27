"""Checks of the harness itself. python -I harness_check.py [case ...]   (ODH_SLOT; prints PASS/FAIL, exit 0 or 1)
  capcut       runcap: a hung case is cut at the cap with a report and exit 124; a cap above 30 min is refused
  killrun      a run that is capped, killed from outside, or whose shell is killed leaves no process, detached
               grandchildren too, and no lock (HARNESS-85)
  roundlock    the round lock: a second owner waits, a dead owner's lock is stale, a live server keeps it, a take in
               the same script counts as the run's own, take/free/show from the command line, the longest waiter is
               next and a dead one loses its place (HARNESS-85)
  memfloor     a scene or round start with too little free memory waits, then stops with a message; a round's server
               takes the round lock (HARNESS-85)
  suitecount   client.py --shards: each case is counted once (pass, pass alone only, fail, cut off, not run), a case
               that fails beside the shards runs once more alone, a capped run says so (HARNESS-85)
  hostchild    server host and child: samples read the child, a reboot makes a new child, stop ends both and bin
               can be written at once (2026-12-18)
  failed_play  play whose client start fails stops the server it started (HARNESS-2)
  logcap       a server whose log passes ODH_LOG_CAP_MB is stopped (HARNESS-6)
  slots        stop all on one slot stops all of that slot (--reuse scenes too) and nothing of another (HARNESS-8)
  badjson      a missing, empty or bad opendream.json_path: one fatal line, exit code 1, no NRE (MISC-44)
  oldjson      a json from another DMCompiler: one fatal line (compile again), exit code 1 (LOG-3)
  zerostate    an empty or bad state file is taken as empty; a killed write keeps the old file (HARNESS-9)
  gatecrash    gate.py: a runner that crashes or runs 0 cases is a FAIL with its reason (HARNESS-9)
  gateknown    gate.py: a failing case is ok only when it is in the committed gate_known.json (SHUTTLE-7 od_dock)
  noserver     a regress run that crashes after the server start leaves no server (HARNESS-9)
  blackshot    a black client frame gives a black shot and a "shot:" line; --os: an all-black OS shot is taken again,
               then filled from the client's own frame (HARNESS-11)
  lockedshot   OD shot / film use the client's own frames (no OS capture): right with the screen locked (HARNESS-12)
  ports        a slot moves out of a port range Windows reserves and says so, or stops with a message if it can't,
               no two slots share a port, child processes use the same ports
  storedzoom   no CEF cache folder keeps a per-host page zoom (read only) (HARNESS-11)
  sceneimports scene helper modules of the same name load apart in one client.py run (movestate after kingbeam)
  resetclient  a reused scene client starts a case with the OpenDream options and probe-set cvars at start values, no
               bug report note
  smokegame    smoke world junctions follow --game: one left from another game is made again
  stalecheck   a compiled json is stale only when its inputs changed by content; gate.build builds DMCompiler only
               for its own sources and does not touch the dll (PERF-13)
  categories   every client case has a category, the change table's categories exist and its patterns match files
               (regress/categories.py; no game)
  gamedefines  play gives CBT to a game whose build.js or build.ts defines it (TG-52: /tg/ consoles drew ERROR)"""
import json, os, shutil, subprocess, sys, tempfile, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path[1:1] = [str(HERE / "parity"), str(HERE / "regress")]
import odh  # noqa: E402

SCENE = HERE / "scenes" / "logflood"


def compile_scene():
    fresh, record = odh.scene_compiled(SCENE / "scene.dme", [])
    if fresh:
        return
    r = subprocess.run([str(odh.OD / "bin/DMCompiler/DMCompiler.exe"), "--suppress-unimplemented", "scene.dme"],
                       cwd=SCENE, capture_output=True, text=True)
    if r.returncode:
        raise SystemExit("compile failed: " + r.stdout[-500:])
    record()


def wait_dead(pid, timeout):
    t0 = time.time()
    while odh.alive(pid) and time.time() - t0 < timeout:
        time.sleep(0.1)
    return not odh.alive(pid)


def case_failed_play():
    seen = {}

    def fake_client(a):
        seen["server"] = odh.load().get("od_server")
        raise SystemExit("simulated client start failure")

    real = odh.cmd_od_client
    odh.cmd_od_client = fake_client
    try:
        odh.cmd_play([str(SCENE), "--dme", "scene.dme", "--no-build", "--detach", "--server-cvar", "log.enabled=false"])
    except SystemExit:
        pass
    finally:
        odh.cmd_od_client = real
    pid = seen.get("server")
    if not pid:
        return "the server did not start"
    if not wait_dead(pid, 5):
        odh.kill(pid)
        return f"server {pid} still runs after the failed play"
    return None


def case_logcap():
    cap_mb = 4
    os.environ["ODH_LOG_CAP_MB"] = str(cap_mb)
    odh.LOG_CAP_MB = cap_mb
    odh.cmd_stop(["od"])
    odh.cmd_od_server([str(SCENE), "--json", "scene.json", "--wait", "-> Ready", "--cvar", "log.enabled=false"])
    pid = odh.load()["od_server"]
    log = Path(odh.load()["od_server_log"])
    # 5 MB/s of log: the cap is passed in about 1 s
    stopped = wait_dead(pid, 15)
    odh.cmd_stop(["od"])
    if not stopped:
        return f"server still ran after 15 s, log {log.stat().st_size / 2 ** 20:.1f} MB (cap {cap_mb})"
    t0 = time.time()  # the guard writes its line after the server is gone
    while "logguard" not in log.read_text(encoding="utf-8", errors="replace")[-500:]:
        if time.time() - t0 > 3:
            return "no logguard line at the end of the log"
        time.sleep(0.1)
    size = log.stat().st_size / 2 ** 20
    if size > cap_mb * 2:
        return f"log {size:.1f} MB, cap {cap_mb}"
    print(f"  logcap: stopped at {size:.1f} MB")
    return None


def case_slots():
    """stop all on slot 7 stops slot 7's processes (a --reuse scene client too) and none of slot 0. Python sleepers
    stand for the engines; the state files are in a temp folder (ODH_STATE_DIR)."""
    tmp = Path(tempfile.mkdtemp(prefix="odh_slots_"))
    procs = [subprocess.Popen([sys.executable, "-I", "-c", "import time; time.sleep(60)"], stdin=subprocess.DEVNULL)
             for _ in range(3)]
    other, game, scene = (p.pid for p in procs)
    try:
        (tmp / "state.json").write_text(json.dumps({"od_server": other}))
        (tmp / "state.slot7.json").write_text(json.dumps({"od_server": game, "scene_od_client": scene}))
        env = {**os.environ, "ODH_STATE_DIR": str(tmp), "ODH_SLOT": "7"}
        r = subprocess.run([sys.executable, "-I", str(HERE / "odh.py"), "stop", "all"], env=env, capture_output=True,
                           text=True)
        if r.returncode:
            return "odh.py stop all failed: " + (r.stdout + r.stderr)[-500:]
        errs = []
        if not odh.alive(other):
            errs.append("stopped slot 0's od_server")
        if not wait_dead(game, 2):
            errs.append("slot 7's od_server still runs")
        if not wait_dead(scene, 2):
            errs.append("slot 7's scene_od_client still runs")
        return "; ".join(errs) or None
    finally:
        for p in procs:
            p.kill()
            p.wait()
        shutil.rmtree(tmp, ignore_errors=True)


def case_badjson():
    """MISC-44: a missing, empty or bad opendream.json_path ends the server with one clear fatal line and exit code 1,
    not a NullReferenceException. Four servers at once, each on its own port."""
    tmp = Path(tempfile.mkdtemp(prefix="odh_badjson_"))
    (tmp / "bad.json").write_text("{ not json")
    (tmp / "null.json").write_text("null")
    missing = tmp / "missing.json"
    runs = {"missing": (str(missing), str(missing.resolve()) + " was not found"),
            "empty": ("", "opendream.json_path is empty"),
            "bad": (str(tmp / "bad.json"), "could not be read"),
            "null": (str(tmp / "null.json"), "could not be read")}
    procs = {}
    try:
        for i, (name, (path, _)) in enumerate(runs.items()):
            port = odh.OD_PORT + 20 + 2 * i  # free in the slot's 40 ports
            procs[name] = subprocess.Popen(
                [str(odh.OD / "bin/Content.Server/OpenDreamServer.exe"), *odh.LOCAL_ONLY, *odh.scene_net(port, port + 1),
                 "--cvar", "log.enabled=false", "--cvar", f"opendream.json_path={path}"],
                cwd=tmp, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        errs = []
        for name, p in procs.items():
            try:
                out = p.communicate(timeout=60)[0].decode("utf-8", "replace")
            except subprocess.TimeoutExpired:
                p.kill()
                out = p.communicate()[0].decode("utf-8", "replace")
                errs.append(f"{name}: still ran after 60 s")
            want = runs[name][1]
            if "NullReferenceException" in out:
                errs.append(f"{name}: NullReferenceException")
            if not any("FATL" in ln and want in ln for ln in out.splitlines()):
                errs.append(f"{name}: no fatal line with '{want}'")
            if p.returncode != 1:
                errs.append(f"{name}: exit code {p.returncode}")
        return "; ".join(errs) or None
    finally:
        for p in procs.values():
            if p.poll() is None:
                p.kill()
        shutil.rmtree(tmp, ignore_errors=True)


def case_oldjson():
    """LOG-3: a json from another DMCompiler (opcode hash changed) or one without a native proc of this runtime
    (__od_savefile_convert renamed) ends the server with one fatal line that says to compile again, exit code 1,
    not a KeyNotFoundException. Made from scenes/logflood's json."""
    tmp = Path(tempfile.mkdtemp(prefix="odh_oldjson_"))
    text = (SCENE / "scene.json").read_text("utf-8")
    hash_now = json.loads(text)["Metadata"]["Version"]
    old_hash = "0123456789ABCDEF0123456789ABCDEF"
    (tmp / "oldhash.json").write_text(text.replace(hash_now, old_hash), "utf-8")
    (tmp / "nonative.json").write_text(text.replace('"__od_savefile_convert"', '"__od_savefile_convurt"'), "utf-8")
    runs = {"oldhash": ["compile it again", old_hash, hash_now],
            "nonative": ["compile it again", "__od_savefile_convert"]}
    procs = {}
    try:
        for i, name in enumerate(runs):
            port = odh.OD_PORT + 28 + 2 * i  # free in the slot's 40 ports (badjson has + 20..27)
            procs[name] = subprocess.Popen(
                [str(odh.OD / "bin/Content.Server/OpenDreamServer.exe"), *odh.LOCAL_ONLY, *odh.scene_net(port, port + 1),
                 "--cvar", "log.enabled=false", "--cvar", f"opendream.json_path={tmp / (name + '.json')}"],
                cwd=tmp, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        errs = []
        for name, p in procs.items():
            try:
                out = p.communicate(timeout=60)[0].decode("utf-8", "replace")
            except subprocess.TimeoutExpired:
                p.kill()
                out = p.communicate()[0].decode("utf-8", "replace")
                errs.append(f"{name}: still ran after 60 s")
            if "KeyNotFoundException" in out or "unhandled" in out:
                errs.append(f"{name}: unhandled exception")
            fatal = [ln for ln in out.splitlines() if "FATL" in ln]
            if len(fatal) != 1 or not all(w in fatal[0] for w in runs[name]):
                errs.append(f"{name}: want one fatal line with {runs[name]}, got {fatal}")
            if p.returncode != 1:
                errs.append(f"{name}: exit code {p.returncode}")
        return "; ".join(errs) or None
    finally:
        for p in procs.values():
            if p.poll() is None:
                p.kill()
        shutil.rmtree(tmp, ignore_errors=True)


def case_zerostate():
    """HARNESS-9: an empty or bad state file (odh.py and parity/procs.py) is taken as empty, and a write killed
    midway leaves the old file whole."""
    import pathlib
    import procs
    tmp = Path(tempfile.mkdtemp(prefix="odh_zerostate_"))
    saved = odh.STATE, procs.STATE
    real_write = pathlib.Path.write_text
    errs = []
    try:
        odh.STATE, procs.STATE = tmp / "state.json", tmp / "parity_state.json"
        for text in ("", "\0" * 26, "{ not json"):
            for f in (odh.STATE, procs.STATE):
                f.write_text(text)
            try:
                if odh.load() != {} or procs.load() != {}:
                    errs.append(f"{text[:4]!r}: load is not empty")
                procs.remember("od_server", 1)
                if json.loads(procs.STATE.read_text()) != {"od_server": 1}:
                    errs.append(f"{text[:4]!r}: remember wrote {procs.STATE.read_text()!r}")
            except Exception as e:  # noqa: BLE001
                errs.append(f"{text[:4]!r}: {type(e).__name__}: {e}")

        def killed_write(self, *a, **k):  # the file is opened (emptied), then the run is killed
            open(self, "w").close()
            raise KeyboardInterrupt("killed mid-write")

        for f in (odh.STATE, procs.STATE):
            f.write_text(json.dumps({"od_server": 2}))
        pathlib.Path.write_text = killed_write
        for write in (lambda: odh.save({"od_server": 3}), lambda: procs.remember("od_server", 3)):
            try:
                write()
            except KeyboardInterrupt:
                pass
        pathlib.Path.write_text = real_write
        for name, f, load in (("odh", odh.STATE, odh.load), ("procs", procs.STATE, procs.load)):
            try:
                if load() != {"od_server": 2}:
                    errs.append(f"{name} state after a killed write: {f.read_text()!r}")
            except Exception as e:  # noqa: BLE001
                errs.append(f"{name} after a killed write: {type(e).__name__}: {e}")
        return "; ".join(errs) or None
    finally:
        pathlib.Path.write_text = real_write
        odh.STATE, procs.STATE = saved
        shutil.rmtree(tmp, ignore_errors=True)


def case_gateknown():
    """A failing case is ok in gate.py only when it is in the committed known-failures list (gate_known.json). With no
    list (no baseline) a failing regress case was taken as known: od_dock failed for a day under "gate: ok". The
    name has no worktree path in it, so one list serves every worktree."""
    import contextlib, io
    import gate
    tmp = Path(tempfile.mkdtemp(prefix="odh_gateknown_"))
    keys = ("OUT", "STATE", "KNOWN", "run_py")
    saved = {k: getattr(gate, k) for k in keys if hasattr(gate, k)}
    log = str(gate.OD / "tools" / "odharness" / "out" / "regress" / "od_x" / "server_od.log")
    code = f"print('FAIL od_x (server log: ' + {log!r} + ')'); print('PASS od_y'); print('1/2 pass'); raise SystemExit(1)"
    errs = []
    try:
        gate.OUT, gate.STATE = tmp, tmp / "state.json"
        gate.KNOWN = tmp / "known.json"
        gate.run_py = lambda args, cwd: subprocess.run([sys.executable, "-I", "-c", code], cwd=cwd,
                                                       capture_output=True, text=True)
        for known, want in ((None, 1), ({"regress": ["od_z"]}, 1), ({"regress": ["od_x"]}, 0)):
            gate.KNOWN.unlink(missing_ok=True)
            if known is not None:
                gate.KNOWN.write_text(json.dumps(known))
            out = io.StringIO()
            try:
                with contextlib.redirect_stdout(out):
                    rc = gate.gate(["--checks", "regress", "--no-build", "--force"])
            except Exception as e:  # noqa: BLE001
                errs.append(f"known {known}: gate raised {type(e).__name__}: {e}")
                continue
            if rc != want:
                errs.append(f"known {known}: rc {rc}, want {want}: {out.getvalue().strip()[:200]}")
        return "; ".join(errs) or None
    finally:
        for k in keys:
            if k in saved:
                setattr(gate, k, saved[k])
            elif hasattr(gate, k):
                delattr(gate, k)
        shutil.rmtree(tmp, ignore_errors=True)


def case_gatecrash():
    """HARNESS-9: a check whose runner crashes or runs no case is a FAIL in gate.py with the reason, with or without
    a baseline. The runners are a python that raises and one that runs 0 cases."""
    import contextlib, io
    import gate
    tmp = Path(tempfile.mkdtemp(prefix="odh_gatecrash_"))
    saved = {k: getattr(gate, k) for k in ("OUT", "STATE", "KNOWN", "run_py", "SMOKE_OUT") if hasattr(gate, k)}
    fakes = {"crash": "print('starting'); raise RuntimeError('boom')", "none": "print('0/0 pass (0s)')"}
    errs = []
    try:
        gate.OUT, gate.STATE, gate.KNOWN = tmp, tmp / "state.json", tmp / "known.json"
        gate.SMOKE_OUT = tmp / "smoke"
        for fake, code in fakes.items():
            gate.run_py = lambda args, cwd, code=code: subprocess.run(
                [sys.executable, "-I", "-c", code], cwd=cwd, capture_output=True, text=True)
            for base in (False, True):
                if base:  # a baseline with no failing case
                    gate.KNOWN.write_text(json.dumps({n: [] for n in gate.checks()}))
                out = io.StringIO()
                try:
                    with contextlib.redirect_stdout(out):
                        rc = gate.gate(["--checks", "regress,client,smoke,render,parity:global", "--no-build",
                                        "--force"])
                except Exception as e:  # noqa: BLE001
                    errs.append(f"{fake}: gate raised {type(e).__name__}: {e}")
                    continue
                text = out.getvalue()
                ok_lines = [ln.split()[1] for ln in text.splitlines() if ln.startswith("ok ")]
                if rc != 1 or ok_lines or "gate: ok" in text:
                    errs.append(f"{fake} (baseline {base}): rc {rc}, ok {ok_lines}")
                elif "(runner)" not in text:
                    errs.append(f"{fake} (baseline {base}): no reason shown")
                gate.KNOWN.unlink(missing_ok=True)
        return "; ".join(errs) or None
    finally:
        for k in ("OUT", "STATE", "KNOWN", "run_py", "SMOKE_OUT"):
            if k in saved:
                setattr(gate, k, saved[k])
            elif hasattr(gate, k):
                delattr(gate, k)
        shutil.rmtree(tmp, ignore_errors=True)


def case_noserver():
    """HARNESS-9: no server outlives a regress run that crashes after it started the server (here the PID record
    raises, as with a bad state file)."""
    import procs
    import regress
    pids = []
    real_spawn, real_remember = odh.spawn, procs.remember

    def spawn(*a, **k):
        pids.append(real_spawn(*a, **k))
        return pids[-1]

    def remember(key, pid):
        raise ValueError("simulated bad state file")

    odh.spawn, procs.remember = spawn, remember
    try:
        regress.run("od", regress.build("trimtext"))
    except Exception:  # noqa: BLE001
        pass
    finally:
        odh.spawn, procs.remember = real_spawn, real_remember
    if not pids:
        return "no server was started"
    left = [p for p in pids if not wait_dead(p, 5)]
    for p in left:
        odh.kill(p)
    return f"server {left} still ran after the crashed run" if left else None


def orange_px(png):
    from PIL import Image
    with Image.open(png) as im:
        return sum(1 for px in im.convert("RGB").getdata() if px == (255, 128, 0))


def case_lockedshot():
    """HARNESS-12: OD shot, film and burst take the client's own drawn frames, so they are right with the screen
    locked (an OS capture is black then). No PrintWindow call is made (odh.ps refuses shot and film here); the
    file has the window's size with the client area where the OS puts it; scenes/holoscan draws orange."""
    import contextlib, io
    import clientshot
    from probe import Probe
    p = Probe("odprobe")
    real_ps = odh.ps
    errs = []

    def ps(cmd, pid, *extra):
        if cmd in ("shot", "film"):
            raise SystemExit(f"OS capture called: {cmd}")
        return real_ps(cmd, pid, *extra)

    try:
        odh.cmd_scene(["holoscan", "480", "480", "--od-only", "--wait", "0", "--no-shot", "--cvar", p.cvar])
        p.wait_ready()
        odh.ps = ps
        pid = odh.load()["scene_od_client"]
        hwnd, _ = clientshot.window(pid)
        w, h, x, y, cw, ch = clientshot.geometry(hwnd)
        text = io.StringIO()
        with contextlib.redirect_stdout(text):
            odh.cmd_shot(["hc_lockedshot", "od"])
        png = odh.OUT / "scene_hc_lockedshot_od.png"
        from PIL import Image
        with Image.open(png) as im:
            size = im.size
        if size != (w, h) or f"client={x},{y},{cw}x{ch}" not in text.getvalue():
            errs.append(f"shot {size}, log {text.getvalue().strip()[-200:]!r}; want {w}x{h} client={x},{y},{cw}x{ch}")
        if orange_px(png) < 100:
            errs.append(f"shot: {orange_px(png)} orange px")
        film = odh.OUT / "scene_hc_lockedfilm_od"
        shutil.rmtree(film, ignore_errors=True)
        with contextlib.redirect_stdout(io.StringIO()):
            odh.cmd_film(["od", "300", "hc_lockedfilm"])
        frames = sorted(film.glob("*.png"))
        if len(frames) < 3 or orange_px(frames[-1]) < 100:
            errs.append(f"film: {len(frames)} frames, last {orange_px(frames[-1]) if frames else 0} orange px")
        return "; ".join(errs) or None
    finally:
        odh.ps = real_ps
        odh.cmd_stop(["scene"])


def case_blackshot():
    """HARNESS-11/12: a black client picture is never hidden: the client's own frame all black (winshot made black
    here) gives a "shot:" line and a black file. With --os (PrintWindow): an all-black shot is taken again after
    drawn frames (one black shot: only while the screen is not locked), then filled from the client's own frame
    (two black shots). scenes/holoscan draws orange."""
    import contextlib, io
    from PIL import Image
    from probe import Probe
    import clientshot
    p = Probe("odprobe")
    real_ps, real_framed = odh.ps, clientshot.framed
    errs = []
    try:
        odh.cmd_scene(["holoscan", "480", "480", "--od-only", "--wait", "0", "--no-shot", "--cvar", p.cvar])
        p.wait_ready()
        clientshot.framed = lambda client, geo: real_framed(Image.new("RGB", client.size), geo)
        text = io.StringIO()
        with contextlib.redirect_stdout(text):
            odh.cmd_shot(["hc_blackshot", "od"])
        clientshot.framed = real_framed
        if "own frame is all black" not in text.getvalue() or orange_px(odh.OUT / "scene_hc_blackshot_od.png"):
            errs.append(f"black client frame: log {text.getvalue().strip()[-300:]!r}")
        # An unpatched OS shot is black while the screen is locked: then the one-black step cannot pass
        pid = odh.load()["scene_od_client"]
        probe_f = odh.OUT / "scene_hc_blackshot_os.png"
        locked = odh.shot_client_black(probe_f, odh.ps("shot", pid, "-Out", probe_f)) is not None
        steps = ((2, "the client's own frame"),) if locked else ((1, "again: not black"), (2, "the client's own frame"))
        for blacks, want in steps:
            left = [blacks]

            def ps(cmd, pid, *extra):
                out = real_ps(cmd, pid, *extra)
                if cmd == "shot" and left[0] > 0:
                    left[0] -= 1
                    f = Path(extra[extra.index("-Out") + 1])
                    x, y, w, h = map(int, odh.re.search(r"client=(-?\d+),(-?\d+),(\d+)x(\d+)", out).groups())
                    with Image.open(f) as im:
                        im = im.convert("RGB")
                    im.paste((0, 0, 0), (x, y, x + w, y + h))
                    im.save(f)
                return out

            odh.ps = ps
            text = io.StringIO()
            with contextlib.redirect_stdout(text):
                odh.cmd_shot(["hc_blackshot", "od", "--os"])
            odh.ps = real_ps
            orange = orange_px(odh.OUT / "scene_hc_blackshot_od.png")
            if want not in text.getvalue() or orange < 100:
                errs.append(f"--os, {blacks} black shot(s): {orange} orange px; log {text.getvalue().strip()[-300:]!r}")
        if locked:
            print("  blackshot: screen locked (OS shot black): the one-black --os step skipped")
        return "; ".join(errs) or None
    finally:
        odh.ps, clientshot.framed = real_ps, real_framed
        odh.cmd_stop(["scene"])


def case_gamedefines():
    """TG-52: play gives CBT to a game whose own build defines it: TGMC's build.js and /tg/'s build.ts (since
    2025-06). /tg/ built with no CBT takes the map editor's icons (MAP_SWITCH): consoles drew map_previews.dmi
    and its "" ERROR state, and the round wrote that into icons/obj/fluff/map_previews.dmi."""
    errs = []
    tmp = Path(tempfile.mkdtemp(prefix="odh_defs_"))
    try:
        for name, text, want in (("build.js", "defines: ['CBT'],", ["CBT"]),
                                 ("build.ts", "      defines: ['CBT', ...get(DefineParameter)],", ["CBT"]),
                                 ("build.ts", "defines: [],", [])):
            game = tmp / name.replace(".", "_") / str(len(want))
            (game / "tools" / "build").mkdir(parents=True)
            (game / "tools" / "build" / name).write_text(text, "utf-8")
            got = odh.game_defines(game)
            if got != want:
                errs.append(f"{name} '{text.strip()}': {got}, want {want}")
        if odh.game_defines(tmp) != []:
            errs.append("no build tool: defines given")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    return "; ".join(errs)


def case_storedzoom():
    """HARNESS-11: no CEF cache folder keeps a page zoom per host (read only). A client stopped while a page was
    zoomed leaves one; the next client in that folder then has its first page zoomed."""
    root = Path(os.environ["APPDATA"]) / "Space Station 14" / "cef_cache"
    found = []
    for prefs in sorted(root.glob("*/Default/Preferences")):
        try:
            zooms = json.loads(prefs.read_text("utf-8")).get("partition", {}).get("per_host_zoom_levels", {})
        except (OSError, ValueError):
            continue
        for hosts in zooms.values():
            for host, v in hosts.items():
                found.append(f"cef_cache/{prefs.parent.parent.name} {host} {v.get('zoom_level')}")
    return ("stored page zoom: " + "; ".join(found)) if found else None


def case_sceneimports():
    """Scene helper modules of the same name (scenes/*/measure.py) in one client.py run: each case gets its own
    (movestate after kingbeam got kingbeam's measure: no attribute 'summary'). No regress file puts a scene folder
    on sys.path for a bare import."""
    import re
    errs = []
    for f in sorted((HERE / "regress").glob("*.py")):
        for n, line in enumerate(f.read_text("utf-8").splitlines(), 1):
            if re.search(r"sys\.path\.insert\(.*(SCENES|[\"']scenes[\"'])", line):
                errs.append(f"{f.name}:{n} puts a scene folder on sys.path")
    import client
    names = {}
    for py in sorted((HERE / "scenes").glob("*/measure.py")):
        names.setdefault(py.stem, []).append(py.parent.name)
    for stem, scenes in names.items():
        for s in scenes:
            m = client.scene_module(s, stem)
            if Path(m.__file__).parent.name != s:
                errs.append(f"scene_module({s!r}, {stem!r}) gave {m.__file__}")
    if not hasattr(client.scene_module("movestate", "measure"), "summary"):
        errs.append("movestate's measure has no summary after the others were loaded")
    return "; ".join(errs) or None


def case_userconfig():
    """A harness-started test client does not read the user's client_config.toml and starts at the defaults.
    The engine finds the user's file through the OS's known folder (not the APPDATA variable), so a temp user folder
    cannot stand in for it; the check only reads the real file (read only, never written by the check):
      (a) a scene client (test probe) runs at the defaults although the user's file sets perf_display / smooth_rotate;
      (b) the user's file has the same bytes and time after;
      (c) a test config left from an earlier start (perf_display = 2) is made new at the next start.
    (a) shows something only while the user's file sets one of them: the check says so."""
    from probe import Probe, ProbeError, USER_DATA
    import hashlib
    errs = []
    user_file = USER_DATA / "client_config.toml"

    def stamp():
        return (hashlib.sha256(user_file.read_bytes()).hexdigest(), user_file.stat().st_mtime) if user_file.exists() else None

    before = stamp()
    user_text = user_file.read_text("utf-8", "replace") if user_file.exists() else ""
    user_set = any(s in user_text for s in ("perf_display = 1", "perf_display = 2", "smooth_rotate = true"))
    stale = odh.OUT / f"client_config_test_s{odh.SLOT}_scene_od_client.toml"
    stale.write_text("[opendream]\nperf_display = 2\nsmooth_rotate = true\n", "utf-8")
    p = Probe("oduserconfig")
    env = dict(os.environ)
    env.pop("ROBUST_CONFIG_FILE", None)
    try:
        subprocess.run([sys.executable, "-I", str(HERE / "odh.py"), "stop", "scene"], env=env, capture_output=True)
        r = subprocess.run([sys.executable, "-I", str(HERE / "odh.py"), "scene", "perfdisplay", "480", "480",
                            "--od-only", "--wait", "0", "--no-shot", "--cvar", p.cvar], env=env,
                           capture_output=True, text=True)
        if r.returncode:
            return "odh.py scene failed: " + (r.stdout + r.stderr)[-500:]
        p.wait_ready()
        options = p.send("clientoptions")
        if options.get("opendream_perf") != "0" or options.get("opendream_smoothrotate") != "False":
            errs.append(f"the test client did not start at the defaults: perf {options.get('opendream_perf')}, "
                        f"smooth rotations {options.get('opendream_smoothrotate')} (the user's file sets them: {user_set})")
    except ProbeError as e:
        errs.append(f"probe: {e}")
    finally:
        subprocess.run([sys.executable, "-I", str(HERE / "odh.py"), "stop", "scene"], env=env, capture_output=True)
    if stamp() != before:
        errs.append("the user's client_config.toml changed")
    if not user_set:
        print("  userconfig: the user's file sets neither perf_display nor smooth_rotate: (a) is a weak check now")
    return "; ".join(errs) or None


def case_resetclient():
    """MISC-51 follow-up: a reused scene client (--reuse) starts the next case with the OpenDream menu options at
    their start values and no bug report note (bugreport's 15 s note showed in holdframes and smoothrot)."""
    import client
    from probe import Probe, ProbeError, USER_DATA, slot_name
    reports = USER_DATA / slot_name("odresetcheck")
    p = Probe("odprobe")
    errs = []
    try:
        client.odh("scene", "perfdisplay", 480, 480, "--od-only", "--wait", 0)
        p.wait_ready()
        first = odh.load().get("scene_od_client")
        start = p.send("clientoptions")
        # Test switches set through the probe (mapgarbage left engine_light_pixel_sources off for lightship)
        switches = {"opendream.engine_light_pixel_sources": "false", "opendream.engine_light_grids": "false",
                    "opendream.icon_wait": "0.3"}
        switch_start = {k: p.get_cvar(k) for k in switches}
        for k, v in switches.items():
            p.set_cvar(k, v)
        # A static switch of a probe verb
        looks_start = p.send("keptlooks", "get")["on"]
        p.send("keptlooks", "off")
        p.set_cvar("opendream.perf_display", 1)
        p.set_cvar("opendream.smooth_rotate", "true")
        p.set_cvar("opendream.bug_report_test", "true")
        p.set_cvar("opendream.bug_report_dir", slot_name("odresetcheck"))
        p.command(".bugreport")
        p.command(".bugreport")  # in 10 s of the first: the note
        end = time.time() + 5
        while time.time() < end and not p.send("clientoptions")["note"]:
            time.sleep(0.05)
        changed = p.send("clientoptions")
        if not changed["note"] or changed == start:
            errs.append(f"could not change the client: {changed}")
        client.odh("scene", "perfdisplay", 480, 480, "--od-only", "--wait", 0)
        p.wait_ready()
        if odh.load().get("scene_od_client") != first:
            errs.append("the client was not reused")
        after = p.send("clientoptions")
        if after != start:
            errs.append(f"reused client: {after}, want the start values {start}")
        switch_after = {k: p.get_cvar(k) for k in switches}
        if switch_after != switch_start:
            errs.append(f"reused client cvars: {switch_after}, want the start values {switch_start}")
        looks_after = p.send("keptlooks", "get")["on"]
        if looks_after != looks_start:
            errs.append(f"reused client: probe switch keptlooks {looks_after}, want {looks_start}")
    except (ProbeError, RuntimeError) as e:
        errs.append(f"probe: {e}")
    finally:
        client.odh("stop", "scene")
        shutil.rmtree(reports, ignore_errors=True)
    return "; ".join(errs) or None


def case_smokegame():
    """smoke.make_work: a junction left by a run with another --game is made again for this game (a worktree's
    out/smoke/world pointed at an old TGMC copy: odsmoke.dme included a file that copy did not have)"""
    import contextlib, io
    sys.path.insert(0, str(HERE / "smoke"))
    import smoke
    tmp = Path(tempfile.mkdtemp(prefix="hc_smokegame_"))
    real = smoke.WORK
    try:
        games = [tmp / "game_a", tmp / "game_b"]
        for g in games:
            (g / "code").mkdir(parents=True)
            (g / "code" / f"{g.name}.dm").write_text("", "utf-8")
            (g / "tgmc.dme").write_text("", "utf-8")
        smoke.WORK = tmp / "world"
        with contextlib.redirect_stdout(io.StringIO()):
            smoke.make_work(games[0])
            smoke.make_work(games[1])
        if not (tmp / "world" / "code" / "game_b.dm").exists():
            return "world/code still points at the first game"
        return None
    finally:
        smoke.WORK = real
        for link in (tmp / "world").glob("*"):
            if link.is_junction():
                os.rmdir(link)  # the junction only
        shutil.rmtree(tmp, ignore_errors=True)


def case_stalecheck():
    """PERF-13 proposal 2: a compiled json is stale only when what the compile reads changed (fingerprint.py).
    A temp scene (scene.dme -> a.dm -> b.dm, an #include of c.dm in #if 0) and a copy of the compiler folder.
    One real compile (about 0.4 s); the other steps are checks only."""
    tmp = Path(tempfile.mkdtemp(prefix="odh_stale_"))
    d, comp = tmp / "scene", tmp / "od" / "bin" / "DMCompiler"
    d.mkdir()
    shutil.copytree(odh.OD / "bin" / "DMCompiler", comp)
    (d / "scene.dme").write_text('#include "a.dm"\n', "utf-8")
    (d / "a.dm").write_text('#include "sub\\b.dm"\n#if 0\n#include "c.dm"\n#endif\n/world/New()\n\t..()\n', "utf-8")
    (d / "sub").mkdir()
    (d / "sub" / "b.dm").write_text("/datum/b/var/x = 1\n", "utf-8")
    dme = d / "scene.dme"
    saved = odh.OD
    try:
        import fingerprint
        saved_comp = fingerprint.COMPILER
    except ImportError:  # the harness before fingerprint.py: odh.OD is all it looks at
        fingerprint = None
    errs = []

    def fresh(step, want, defs=()):
        got = odh.scene_compiled(dme, list(defs))[0]
        if got != want:
            errs.append(f"{step}: {'fresh' if got else 'stale'}, want {'fresh' if want else 'stale'}")

    def bump(f):  # a new mtime (later than the json), same content (git checkout, touch)
        time.sleep(0.02)
        t = time.time_ns()
        os.utime(f, ns=(t, t))

    try:
        r = subprocess.run([str(saved / "bin/DMCompiler/DMCompiler.exe"), "--suppress-unimplemented", "scene.dme"],
                           cwd=d, capture_output=True, text=True)
        if r.returncode:
            return "compile failed: " + r.stdout[-500:]
        # the checks look at the copy of the compiler (same bytes as the one that compiled)
        odh.OD = tmp / "od"
        if fingerprint:
            fingerprint.COMPILER = comp
        odh.scene_compiled(dme, [])[1]()
        fresh("after compile", True)
        bump(comp / "DMCompiler.dll")
        bump(comp / "DMStandard" / "_Standard.dm")
        fresh("compiler touched, same bytes (a build of OpenDreamShared only)", True)
        bump(d / "a.dm")
        bump(d / "sub" / "b.dm")
        fresh("inputs touched, same content (branch switch)", True)
        fresh("again (new mtimes kept)", True)
        fresh("other define", False, ["X"])
        b = (d / "sub" / "b.dm").read_bytes()
        (d / "sub" / "b.dm").write_bytes(b.replace(b"1", b"2"))
        fresh("included file changed", False)
        (d / "sub" / "b.dm").write_bytes(b)
        fresh("included file back", True)
        (d / "c.dm").write_text("\n", "utf-8")
        fresh("a missing included file now there", False)
        (d / "c.dm").unlink()
        fresh("and gone again", True)
        std = comp / "DMStandard" / "_Standard.dm"
        s = std.read_bytes()
        std.write_bytes(s + b"\n")
        fresh("DMStandard changed", False)
        std.write_bytes(s)
        fresh("DMStandard back", True)
        dll = comp / "DMCompiler.dll"
        dll.write_bytes(dll.read_bytes() + b"\0")
        fresh("compiler dll changed (json of another compiler)", False)
        shutil.copyfile(saved / "bin/DMCompiler/DMCompiler.dll", dll)
        fresh("compiler dll back", True)
        js = d / "scene.json"
        js.write_text(js.read_text("utf-8").replace('"Version"', '"Version" '), "utf-8")
        fresh("json written by another compile", False)
        if fingerprint:
            fingerprint.fp_path(js).unlink()
            fresh("json with no fingerprint", False)
            odh.scene_compiled(dme, [])[1]()
            fresh("recorded with no fingerprint before", True)
            record = odh.scene_compiled(dme, [])[1]
            time.sleep(0.05)  # the edit must be later than the check's start on the file clock
            (d / "sub" / "b.dm").write_bytes(b.replace(b"1", b"3"))
            record()
            fresh("file changed during the compile", False)
    except Exception as e:  # noqa: BLE001
        errs.append(f"{type(e).__name__}: {e}")
    finally:
        odh.OD = saved
        if fingerprint:
            fingerprint.COMPILER = saved_comp
        shutil.rmtree(tmp, ignore_errors=True)
    errs += gate_build_checks()
    return "; ".join(errs) or None


def gate_build_checks():
    """gate.build: the compiler is built only for its own sources (DMCompiler and what its csproj references, not
    OpenDreamShared), and a build that changed nothing leaves the dll alone (no touch: it made every json stale).
    dotnet is a fake here."""
    import re
    import gate
    errs = []
    refs = re.findall(r'ProjectReference Include="\.\.\\([^"]+)\\[^\\"]+\.csproj"',
                      (odh.OD / "DMCompiler" / "DMCompiler.csproj").read_text("utf-8"))
    want = {"DMCompiler", *(x.replace("\\", "/") for x in refs)}
    if set(gate.PROJECTS["compiler"][2]) != want:
        errs.append(f"compiler roots {gate.PROJECTS['compiler'][2]}, csproj gives {sorted(want)}")
    tmp = Path(tempfile.mkdtemp(prefix="odh_gatebuild_"))
    saved = {k: getattr(gate, k) for k in ("OD", "OUT", "BUILDS") if hasattr(gate, k)}
    real_run = gate.subprocess.run
    calls = []
    try:
        gate.OD, gate.OUT = tmp, tmp / "out"
        gate.BUILDS = tmp / "out" / "builds.json"
        for r in [*gate.PROJECTS["compiler"][2], "OpenDreamShared"]:
            (tmp / r).mkdir(parents=True, exist_ok=True)
            (tmp / r / "x.cs").write_text("//", "utf-8")
        out = tmp / gate.PROJECTS["compiler"][1]
        out.parent.mkdir(parents=True)
        out.write_bytes(b"dll")
        later = out.stat().st_mtime_ns + 10 ** 10
        gate.subprocess.run = lambda *a, **k: calls.append(a) or subprocess.CompletedProcess(a, 0, "", "")
        os.utime(tmp / "OpenDreamShared" / "x.cs", ns=(later, later))
        gate.build(["compiler"])
        if calls:
            errs.append("gate.build built DMCompiler for an OpenDreamShared change")
        calls.clear()
        os.utime(tmp / "DMCompiler" / "x.cs", ns=(later, later))
        os.utime(out, ns=(later - 10 ** 11, later - 10 ** 11))
        before = out.stat().st_mtime_ns
        gate.build(["compiler"])
        if len(calls) != 1:
            errs.append(f"DMCompiler change: {len(calls)} builds, want 1")
        if out.stat().st_mtime_ns != before:
            errs.append("gate.build touched the dll after a build")
        calls.clear()
        gate.build(["compiler"])
        if calls:
            errs.append("gate.build built DMCompiler again with no new change")
    except Exception as e:  # noqa: BLE001
        errs.append(f"gate.build: {type(e).__name__}: {e}")
    finally:
        gate.subprocess.run = real_run
        for k, v in saved.items():
            setattr(gate, k, v)
        shutil.rmtree(tmp, ignore_errors=True)
    return errs


def case_capcut():
    """runcap: a case that hangs in a child is cut at the cap; the report names the running, done and not-run cases;
    a cap above 30 min is refused; an inner runner keeps to its parent's deadline"""
    errs = []
    tmp = Path(tempfile.mkdtemp(prefix="capcut_"))
    base = {**os.environ, "ODH_CAP_SELFTEST": "1", "ODH_STATE_DIR": str(tmp), "PYTHONIOENCODING": "utf-8"}
    for k in ("ODH_MAX_MINUTES", "ODH_MAX_MINUTES_FORCE", "ODH_CAP_DEADLINE"):
        base.pop(k, None)
    client = [sys.executable, "-I", str(HERE / "regress" / "client.py"), "capquick", "capsleep", "capafter"]

    def run(env, timeout=60):
        t0 = time.time()
        try:
            r = subprocess.run(client, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace",
                               timeout=timeout)
            return r.returncode, r.stdout + r.stderr, time.time() - t0
        except subprocess.TimeoutExpired as e:
            return None, (e.stdout or b"").decode("utf-8", "replace") if isinstance(e.stdout, bytes) else (e.stdout or ""), timeout
    try:
        code, out, dt = run({**base, "ODH_MAX_MINUTES": "0.08"})
        want = ["[cap] client.py: capquick starts", "[cap] running: capsleep", "[cap] done: PASS capquick",
                "[cap] not run (1): capafter", "CAPPED after 0.08 min"]
        if code != 124:
            errs.append(f"hung case: exit {code}, want 124 within 60 s")
        errs += [f"no {w!r} line" for w in want if w not in out]
        if dt > 30:
            errs.append(f"cut after {dt:.0f} s, want about 5")
        pids = [int(x) for m in [l for l in out.splitlines() if l.startswith("[cap] stopped PIDs:")]
                for x in m.split(":", 1)[1].split() if x.isdigit()]
        if not pids:
            errs.append("no child PID stopped")
        errs += [f"PID {p} still alive" for p in pids if odh.alive(p)]
        code, out, _ = run({**base, "ODH_MAX_MINUTES": "45"})
        if code != 2 or "refused" not in out or "capquick" in out:
            errs.append(f"ODH_MAX_MINUTES=45 with no force: exit {code}, want 2, refused, no case run")
        code, out, dt = run({**base, "ODH_CAP_DEADLINE": f"{time.time() + 25:.3f}"})
        if code != 124 or dt > 20:
            errs.append(f"parent deadline in 25 s: exit {code} after {dt:.0f} s, want 124 after about 5 s")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    if errs:
        print(out[-1500:])
    return "; ".join(errs)


def case_killrun():
    """HARNESS-85: a stopped suite left 31 processes. client.py selftest case captree starts a detached python with a
    child of its own; the run is then capped, killed by its PID alone, or loses its shell"""
    errs = []
    tmp = Path(tempfile.mkdtemp(prefix="killrun_"))
    tree = tmp / "tree.txt"
    lock = tmp / "lock"
    env = {**os.environ, "ODH_CAP_SELFTEST": "1", "ODH_STATE_DIR": str(tmp), "PYTHONIOENCODING": "utf-8",
           "ODH_CAP_TREE": str(tree), "ODH_ROUND_LOCK_DIR": str(lock)}
    for k in ("ODH_MAX_MINUTES", "ODH_MAX_MINUTES_FORCE", "ODH_CAP_DEADLINE", "ODH_ROUND_LOCK"):
        env.pop(k, None)
    client = [sys.executable, "-I", str(HERE / "regress" / "client.py"), "captree"]
    shell = tmp / "shell.py"
    shell.write_text("import subprocess, sys\nsubprocess.run(sys.argv[1:])\n", "utf-8")
    try:
        for how, args, more in (("capped", client, {"ODH_MAX_MINUTES": "0.15"}), ("killed", client, {}),
                                ("shell killed", [sys.executable, "-I", str(shell), *client], {})):
            tree.unlink(missing_ok=True)
            p = subprocess.Popen(args, env={**env, **more}, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
            end = time.time() + 30
            pids = []
            while len(pids) < 3 and time.time() < end:
                pids = [int(x) for x in tree.read_text("utf-8").split()] if tree.exists() else []
                time.sleep(0.1)
            if len(pids) < 3 or not all(map(odh.alive, pids)):
                errs.append(f"{how}: the processes did not start: {pids}")
            if not lock.exists():
                errs.append(f"{how}: the run does not hold the lock")
            if how != "capped":
                odh._kill_one(p.pid)
            out = p.communicate(timeout=60)[0].decode("utf-8", "replace")
            left = [x for x in pids if not wait_dead(x, 5)]
            if left:
                errs.append(f"{how}: still running {left}")
            for x in left:
                odh._kill_one(x)
            if how == "capped" and (p.returncode != 124 or "still running: none" not in out):
                errs.append(f"capped: exit {p.returncode}, want 124 and 'still running: none'")
            held = subprocess.run([sys.executable, "-I", str(HERE / "roundlock.py"), "take", "next"], env=env,
                                  capture_output=True, text=True)
            if held.returncode:
                errs.append(f"{how}: the lock is not free for the next: {held.stdout.strip()}")
            subprocess.run([sys.executable, "-I", str(HERE / "roundlock.py"), "free", "next"], env=env, capture_output=True)
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    return "; ".join(errs)


def case_roundlock():
    """HARNESS-85: the lock goes by its owner's process, not its age"""
    errs = []
    tmp = Path(tempfile.mkdtemp(prefix="roundlock_"))
    env = {**os.environ, "ODH_ROUND_LOCK_DIR": str(tmp / "lock")}
    env.pop("ODH_ROUND_LOCK", None)
    lock = [sys.executable, "-I", str(HERE / "roundlock.py")]

    def cli(*a, **more):
        r = subprocess.run([*lock, *a], env={**env, **more}, capture_output=True, text=True)
        return r.returncode, r.stdout.strip()

    def script(name, text):
        f = tmp / f"{name}.py"
        f.write_text(f"import sys, time, subprocess\nsys.path.insert(0, {str(HERE)!r})\nimport roundlock, safestart\n"
                     + text, "utf-8")
        return [sys.executable, "-I", str(f)]

    def start(args):
        p = subprocess.Popen(args, env=env, stdout=subprocess.PIPE, text=True)
        p.stdout.readline()
        return p

    def want(what, got, code, word=""):
        if got[0] != code or word not in got[1]:
            errs.append(f"{what}: exit {got[0]} {got[1]!r}, want {code} with {word!r}")
    sleeper = subprocess.Popen([sys.executable, "-I", "-c", "import time; time.sleep(120)"])
    procs = [sleeper]
    try:
        want("show with no lock", cli("show"), 0, "free")
        hold = script("hold", "roundlock.take('first'); print('ok', flush=True); time.sleep(120)")
        procs.append(start(hold))
        old = time.time() - 3 * 3600
        os.utime(tmp / "lock", (old, old))
        os.utime(tmp / "lock" / "owner.txt", (old, old))
        want("take beside a 3 h old lock of a live run", cli("take", "second"), 1, "held by 'first'")
        want("free of another's lock", cli("free", "second"), 1, "not yours")
        odh._kill_one(procs[-1].pid)
        want("take after the owner was killed", cli("take", "second"), 0, "taken")
        want("take again by the same name", cli("take", "second"), 0, "taken")
        want("free", cli("free", "second"), 0, "free")
        procs.append(start(script("game", f"roundlock.take('round'); roundlock.set_game({sleeper.pid})\n"
                                          "print('ok', flush=True); time.sleep(120)")))
        odh._kill_one(procs[-1].pid)
        want("take while the dead owner's server runs", cli("take", "third"), 1, "held by 'round'")
        odh._kill_one(sleeper.pid)
        want("take after that server ended", cli("take", "third"), 0, "taken")
        # Three waiters in a known order; the second dies in the queue; one that asks later without waiting gets nothing
        line = []
        for n in ("w1", "w2", "w3"):
            line.append(subprocess.Popen([*lock, "take", n, "60"], env=env, stdout=subprocess.PIPE, text=True))
            end = time.time() + 10
            while n not in cli("show")[1] and time.time() < end:
                time.sleep(0.1)
        procs += line
        want("show with waiters", cli("show"), 0, "waiting: w1, w2, w3")
        odh._kill_one(line[1].pid)
        cli("free", "third")
        want("a take that skips the queue", cli("take", "late"), 1, "")
        got = []
        for n, p in (("w1", line[0]), ("w3", line[2])):
            p.wait(20)
            got.append(cli("show")[1].split("'")[1:2])
            cli("free", n)
        if got != [["w1"], ["w3"]]:
            errs.append(f"queue order {got}, want w1 then w3 (w2 died)")
        want("take with the queue empty", cli("take", "third"), 0, "taken")
        inner = "roundlock.ours()"
        other = subprocess.run(script("inner", f"print({inner})"), env=env, capture_output=True, text=True).stdout.strip()
        named = subprocess.run(script("inner", f"print({inner})"), env={**env, "ODH_ROUND_LOCK": "third"},
                               capture_output=True, text=True).stdout.strip()
        cli("free", "third")
        same = subprocess.run(script("outer", f"subprocess.run({[*lock, 'take', 'mine']!r}, capture_output=True)\n"
                                              f"subprocess.run({script('inner', f'print({inner})')!r})"),
                              env=env, capture_output=True, text=True).stdout.strip()
        cli("free", "mine")
        # In this check all commands have one shell above them, so "other" sees its own lock too
        if (named, same) != ("True", "True"):
            errs.append(f"own lock: by ODH_ROUND_LOCK {named}, in the same script {same}, want True (other {other})")
        if list(tmp.glob("lock")):
            errs.append("the lock is left")
    finally:
        for p in procs:
            p.kill()
        shutil.rmtree(tmp, ignore_errors=True)
    return "; ".join(errs)


def case_memfloor():
    """HARNESS-85: the memory check is a hard stop in the harness's own start of a server or client"""
    errs = []
    for what, free, js, word in (("scene", "2.5", "scene.json", "a scene start needs 3 GB"),
                                 ("round", "8.5", "big.json", "a round start needs 9 GB"), ("scene", "3.5", "scene.json", ""),
                                 ("round", "9.5", "big.json", "")):
        tmp = Path(tempfile.mkdtemp(prefix="memfloor_"))
        try:
            (tmp / "scene.json").write_text("{}", "utf-8")
            with open(tmp / "big.json", "wb") as f:
                f.truncate(20 * 2 ** 20)
            exe = tmp / "OpenDreamServer.exe"  # python under the server's name
            shutil.copy(Path(sys.base_prefix) / "python.exe", exe)
            for dll in Path(sys.base_prefix).glob("*.dll"):
                shutil.copy(dll, tmp / dll.name)
            t = tmp / "t.py"
            t.write_text(f"import sys\nsys.path.insert(0, {str(HERE)!r})\nimport odh\n"
                         f"pid = odh.spawn([{str(exe)!r}, '-I', '-c', 'import time; time.sleep(3)', {js!r}], "
                         f"{str(tmp / 'log')!r}, {str(tmp)!r})\nimport roundlock\nprint('started', "
                         f"roundlock.describe())\n", "utf-8")
            r = subprocess.run([sys.executable, "-I", str(t)], capture_output=True, text=True,
                               env={**os.environ, "ODH_TEST_FREE_GB": free, "ODH_MEM_WAIT_S": "1",
                                    "ODH_ROUND_LOCK_DIR": str(tmp / "lock"), "PYTHONHOME": sys.base_prefix})
            out = r.stdout + r.stderr
            if word and (r.returncode == 0 or "NOT STARTED" not in out or word not in out or "started" in r.stdout):
                errs.append(f"{what} start at {free} GB: exit {r.returncode} {out[-200:]!r}, want refused: {word}")
            held = what == "round" and not word
            if held != ("held by" in r.stdout and "server" in r.stdout):
                errs.append(f"{what} start at {free} GB: lock {out[-200:]!r}, want {'held' if held else 'free'}")
            if not word and "started" not in out:
                errs.append(f"{what} start at {free} GB refused: {out[-300:]}")
        finally:
            time.sleep(3.2 if not word else 0)  # the stand-in server ends
            shutil.rmtree(tmp, ignore_errors=True)
    return "; ".join(errs)


def case_suitecount():
    """HARNESS-85: a capped suite said 317 pass, 8 fail and 5 not run of 331 cases: the case cut off was in no count"""
    errs = []
    tmp = Path(tempfile.mkdtemp(prefix="suitecount_"))
    slot = odh.SLOT + 1000
    base = {**os.environ, "ODH_CAP_SELFTEST": "1", "ODH_STATE_DIR": str(tmp), "PYTHONIOENCODING": "utf-8",
            "ODH_ROUND_LOCK_DIR": str(tmp / "lock"), "ODH_SLOT": str(slot)}
    for k in ("ODH_MAX_MINUTES", "ODH_CAP_DEADLINE", "ODH_ROUND_LOCK"):
        base.pop(k, None)
    kept = {f: f.read_bytes() if f.exists() else None for f in (HERE / "out" / "client_case_times.json",
                                                               HERE / "out" / "scene_plan.json")}

    def run(names, mark, **more):
        r = subprocess.run([sys.executable, "-I", str(HERE / "regress" / "client.py"), *names, "--shards", "2", "--slots",
                            f"{slot},{slot + 1}"], env={**base, "ODH_CAP_TREE": str(tmp / mark), **more},
                           capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=120)
        return r.returncode, r.stdout + r.stderr
    try:
        queue = tmp / "queue"
        queue.mkdir()
        for i in range(300):
            (queue / f"{i:04d}.todo").write_text(f"c{i}", "utf-8")
        taker = tmp / "taker.py"
        taker.write_text(f"import sys\nsys.path[:0] = [{str(HERE / 'regress')!r}, {str(HERE)!r}]\nimport shards\n"
                         f"print(*shards.take_cases({str(queue)!r}, sys.argv[1]))\n", "utf-8")
        takers = [subprocess.Popen([sys.executable, "-I", str(taker), str(i)], stdout=subprocess.PIPE, text=True)
                  for i in range(6)]
        took = [c for p in takers for c in p.communicate()[0].split()]
        if sorted(took) != sorted(f"c{i}" for i in range(300)):
            errs.append(f"queue of 300 cases and 6 shards: {len(took)} taken, {len(set(took))} different")
        for names, mark, more, code, words in (
                (["capquick", "capbad", "capflaky", "caplimit", "capafter"], "a", {}, 1,
                 ["5 cases: 2 pass, 2 pass alone only (capflaky caplimit), 1 fail (capbad)", "4/5 pass (",
                  "capflaky: FAILED beside the other shards, passed alone. It failed with: capflaky: first run"]),
                (["capquick", "caplimit"], "b", {}, 0, ["2 cases: 1 pass, 1 pass alone only (caplimit), 0 fail"]),
                (["capquick", "capflaky"], "c", {}, 1, ["2 cases: 1 pass, 1 pass alone only (capflaky), 0 fail"]),
                (["capquick", "capsleep", "capafter"], "d", {"ODH_MAX_MINUTES": "0.6"}, 124,
                 ["3 cases: 1 pass, 0 fail, 1 cut off (capsleep), 1 not run (capafter)", "CAPPED"])):
            got, out = run(names, mark, **more)
            errs += [f"{' '.join(names)}: no {w!r}" for w in words if w not in out]
            if got != code:
                errs.append(f"{' '.join(names)}: exit {got}, want {code}")
            if errs:
                print(out[-2500:])
                break
    finally:
        for f, data in kept.items():
            f.unlink(missing_ok=True) if data is None else f.write_bytes(data)
        shutil.rmtree(tmp, ignore_errors=True)
        shutil.rmtree(HERE / "out" / "shards" / f"s{slot + 1}", ignore_errors=True)
    return "; ".join(errs)


def case_hostchild():
    """Since world.Reboot() support OpenDreamServer.exe is a host with the server as its child, a new one at each
    reboot. A server that holds ~400 MB (its end takes a while, as a /tg/ server's) reboots once; samples read the
    child (hundreds of MB, not the host's few tens); odh stop returns only when host and child are gone, and bin can
    be written at once (a child that lived on kept its dlls locked: copies over bin failed)."""
    import procmem
    scene = HERE / "scenes" / "hostchild"
    fresh, record = odh.scene_compiled(scene / "scene.dme", [])
    if not fresh:
        r = subprocess.run([str(odh.OD / "bin/DMCompiler/DMCompiler.exe"), "--suppress-unimplemented", "scene.dme"],
                           cwd=scene, capture_output=True, text=True)
        if r.returncode:
            return "compile failed: " + r.stdout[-500:]
        record()
    marker = scene / "hostchild_rebooted.txt"
    marker.unlink(missing_ok=True)
    log = odh.OUT / "od_server.log"
    errs = []
    try:
        odh.cmd_od_server([str(scene), "--json", "scene.json", "--wait", "HOSTCHILD ready first"])
        host = odh.load()["od_server"]
        first = odh.server_pid(host)
        if first == host:
            return f"host {host} has no server child"
        mb, host_mb = procmem.private_mb(first) or 0, procmem.private_mb(host) or 0
        print(f"  host {host} {host_mb:.0f} MB, server {first} {mb:.0f} MB")
        if mb < 300:
            errs.append(f"server child sample {mb:.0f} MB, expected hundreds")
        odh.wait_log(log, "HOSTCHILD ready after reboot", 60, host)
        second = odh.server_pid(host)
        if second in (first, host) or odh.alive(first):
            errs.append(f"after the reboot: child {second} (before {first}, alive {odh.alive(first)})")
        t0 = time.time()
        odh.cmd_stop(["od-server"])
        took = time.time() - t0
        left = [p for p in (host, first, second) if odh.alive(p)]
        print(f"  stop took {took:.1f} s, left {left}")
        if left:
            errs.append(f"left after stop: {left}")
        if took > 15:
            errs.append(f"stop took {took:.1f} s")
        dll = odh.OD / "bin/Content.Server/OpenDreamRuntime.dll"
        try:
            with open(dll, "r+b"):
                pass
        except OSError as e:
            errs.append(f"bin still locked right after stop: {e}")
    finally:
        odh.cmd_stop(["od-server"])
        marker.unlink(missing_ok=True)
    return "; ".join(errs) or None


def case_categories():
    """client.py categories (regress/categories.py), no game: every case has known categories, every path entry's
    categories exist and its pattern matches a file, a smoke set exists; --changed on a range gives cases"""
    import client
    import case_select
    faults = case_select.check(client.CASES)
    if not faults:
        got, _, _ = case_select.by_change(client.CASES, "HEAD~1..HEAD")
        if got is None:
            faults.append("by_change gave nothing")
    return "; ".join(faults[:10]) + (f" (+{len(faults) - 10})" if len(faults) > 10 else "") or None


def case_ports():
    import socket
    import ports
    kinds = {"game": ports.GAME, "metrics": ports.METRICS}
    used = lambda g, m, s: {p + m + ports.STEP * s for p in g}  # noqa: E731
    if ports.pick(99, [(5357, 5357)]) != ({g: 0 for g in ports.MOVES}, []):
        return "a slot with free ports moved"
    for name, group in kinds.items():
        for port in (min(used(group, 0, 99)), max(used(group, 0, 99))):
            moves, told = ports.pick(99, [(port - 50, port + 50)])
            if not moves.get(group) or len(told) != 1 or f"{port - 50}-{port + 50}" not in told[0]:
                return f"{name}: port {port} reserved: moves {moves.get(group)}, told {told}"
            if ports.hit(used(group, moves[group], 99), [(port - 50, port + 50)]):
                return f"{name}: moved into the reserved range"
    moves, told = ports.pick(99, [(1, 65535)])
    if moves or not all("Use another ODH_SLOT" in t for t in told):
        return f"everything reserved: moves {moves}, told {told}"
    # No two slots share a port, whether they moved or not
    spans = [(name, m, min(used(g, m, 0)), max(used(g, m, 160))) for name, g in kinds.items() for m in ports.MOVES[g]]
    for i, a in enumerate(spans):
        for b in spans[i + 1:]:
            if a[2] <= b[3] and b[2] <= a[3]:
                return f"ports of {a} and {b} meet"
    # Child processes use the parent's answer and print nothing. A shard has another slot and checks for itself.
    script = "import sys; sys.path.insert(0, sys.argv[1]); import ports; print(ports.port(26400), ports.problem())"
    with tempfile.TemporaryDirectory() as tmp:
        f = Path(tmp) / "child.py"
        f.write_text(script, "utf-8")
        for slot, moved, want in ((99, "99:-14000:0", "16360 None"), (99, "99::0", "30360 slot 99 has no free ports")):
            r = subprocess.run([sys.executable, "-I", str(f), str(HERE)], capture_output=True, text=True,
                               env={**os.environ, "ODH_SLOT": str(slot), "ODH_PORT_MOVES": moved})
            if not r.stdout.startswith(want) or r.stderr:
                return f"child with {moved}: {r.stdout} {r.stderr}"
    # Bind this slot's real ports. One in use by a program is fine, one refused by Windows (10013) isn't.
    for kind, bases in ((socket.SOCK_STREAM, ports.GAME + ports.METRICS), (socket.SOCK_DGRAM, range(26400, 26440))):
        for base in bases:
            with socket.socket(socket.AF_INET, kind) as s:
                try:
                    s.bind(("127.0.0.1", ports.port(base)))
                except OSError as e:
                    if e.winerror == 10013:
                        return f"port {ports.port(base)} is refused: {e}"
    return None


CASES = {"ports": case_ports, "capcut": case_capcut, "killrun": case_killrun, "roundlock": case_roundlock, "memfloor": case_memfloor,
         "suitecount": case_suitecount,
         "categories": case_categories, "hostchild": case_hostchild, "userconfig": case_userconfig, "resetclient": case_resetclient, "failed_play": case_failed_play, "logcap": case_logcap, "slots": case_slots, "badjson": case_badjson,
         "oldjson": case_oldjson, "zerostate": case_zerostate, "gatecrash": case_gatecrash, "gateknown": case_gateknown,
         "noserver": case_noserver, "blackshot": case_blackshot, "lockedshot": case_lockedshot, "smokegame": case_smokegame, "storedzoom": case_storedzoom,
         "sceneimports": case_sceneimports, "stalecheck": case_stalecheck, "gamedefines": case_gamedefines}
NEED_SCENE = {"failed_play", "logcap", "oldjson"}

if __name__ == "__main__":
    names = sys.argv[1:] or list(CASES)
    import runcap
    cap = runcap.start("harness_check", names)
    if NEED_SCENE & set(names):
        compile_scene()
    bad = 0
    for n in names:
        cap.case(n)
        t0 = time.time()
        err = CASES[n]()
        print(f"{'FAIL' if err else 'PASS'} {n} ({time.time() - t0:.1f}s){': ' + err if err else ''}", flush=True)
        cap.done(n, not err, time.time() - t0)
        bad += bool(err)
    sys.exit(1 if bad else 0)
