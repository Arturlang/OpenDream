"""Checks of the harness itself. python -I harness_check.py [case ...]   (ODH_SLOT; prints PASS/FAIL, exit 0 or 1)
  failed_play  play whose client start fails stops the server it started (HARNESS-2)
  logcap       a server whose log passes ODH_LOG_CAP_MB is stopped (HARNESS-6)
  slots        stop all on one slot stops all of that slot (--reuse scenes too) and nothing of another (HARNESS-8)
  badjson      a missing, empty or bad opendream.json_path: one fatal line, exit code 1, no NRE (MISC-44)
  oldjson      a json from another DMCompiler: one fatal line (compile again), exit code 1 (LOG-3)
  zerostate    an empty or bad state file is taken as empty; a killed write keeps the old file (HARNESS-9)
  gatecrash    gate.py: a runner that crashes or runs 0 cases is a FAIL with its reason (HARNESS-9)
  noserver     a regress run that crashes after the server start leaves no server (HARNESS-9)
  blackshot    an all-black OD shot is taken again, then filled from the client's own frame (HARNESS-11)
  storedzoom   no CEF cache folder keeps a per-host page zoom (read only) (HARNESS-11)
  sceneimports scene helper modules of the same name load apart in one client.py run (movestate after kingbeam)
  resetclient  a reused scene client starts a case with the OpenDream options at start values, no bug report note"""
import json, os, shutil, subprocess, sys, tempfile, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path[1:1] = [str(HERE / "parity"), str(HERE / "regress")]
import odh  # noqa: E402

SCENE = HERE / "scenes" / "logflood"


def compile_scene():
    r = subprocess.run([str(odh.OD / "bin/DMCompiler/DMCompiler.exe"), "--suppress-unimplemented", "scene.dme"],
                       cwd=SCENE, capture_output=True, text=True)
    if r.returncode:
        raise SystemExit("compile failed: " + r.stdout[-500:])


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


def case_gatecrash():
    """HARNESS-9: a check whose runner crashes or runs no case is a FAIL in gate.py with the reason, with or without
    a baseline. The runners are a python that raises and one that runs 0 cases."""
    import contextlib, io
    import gate
    tmp = Path(tempfile.mkdtemp(prefix="odh_gatecrash_"))
    saved = {k: getattr(gate, k) for k in ("OUT", "STATE", "BASELINE", "run_py", "SMOKE_OUT") if hasattr(gate, k)}
    fakes = {"crash": "print('starting'); raise RuntimeError('boom')", "none": "print('0/0 pass (0s)')"}
    errs = []
    try:
        gate.OUT, gate.STATE, gate.BASELINE = tmp, tmp / "state.json", tmp / "baseline.json"
        gate.SMOKE_OUT = tmp / "smoke"
        for fake, code in fakes.items():
            gate.run_py = lambda args, cwd, code=code: subprocess.run(
                [sys.executable, "-I", "-c", code], cwd=cwd, capture_output=True, text=True)
            for base in (False, True):
                if base:  # a baseline with no failing case
                    gate.BASELINE.write_text(json.dumps({n: {"fails": []} for n in gate.checks()}))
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
                gate.BASELINE.unlink(missing_ok=True)
        return "; ".join(errs) or None
    finally:
        for k in ("OUT", "STATE", "BASELINE", "run_py", "SMOKE_OUT"):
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


def case_blackshot():
    """HARNESS-11: an all-black PrintWindow shot of the OD client is taken again after drawn frames (one black
    shot), then filled from the client's own frame (two black shots). scenes/holoscan draws orange."""
    import contextlib, io
    from PIL import Image
    from probe import Probe
    p = Probe("odprobe")
    real_ps = odh.ps
    errs = []
    try:
        odh.cmd_scene(["holoscan", "480", "480", "--od-only", "--wait", "0", "--no-shot", "--cvar", p.cvar])
        p.wait_ready()
        for blacks, want in ((1, "again: not black"), (2, "the client's own frame")):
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
                odh.cmd_shot(["hc_blackshot", "od"])
            odh.ps = real_ps
            with Image.open(odh.OUT / "scene_hc_blackshot_od.png") as im:
                orange = sum(1 for px in im.convert("RGB").getdata() if px == (255, 128, 0))
            if want not in text.getvalue() or orange < 100:
                errs.append(f"{blacks} black shot(s): {orange} orange px; log {text.getvalue().strip()[-300:]!r}")
        return "; ".join(errs) or None
    finally:
        odh.ps = real_ps
        odh.cmd_stop(["scene"])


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
    except (ProbeError, RuntimeError) as e:
        errs.append(f"probe: {e}")
    finally:
        client.odh("stop", "scene")
        shutil.rmtree(reports, ignore_errors=True)
    return "; ".join(errs) or None


CASES = {"resetclient": case_resetclient, "failed_play": case_failed_play, "logcap": case_logcap, "slots": case_slots, "badjson": case_badjson,
         "oldjson": case_oldjson, "zerostate": case_zerostate, "gatecrash": case_gatecrash,
         "noserver": case_noserver, "blackshot": case_blackshot, "storedzoom": case_storedzoom,
         "sceneimports": case_sceneimports}
NEED_SCENE = {"failed_play", "logcap", "oldjson"}

if __name__ == "__main__":
    names = sys.argv[1:] or list(CASES)
    if NEED_SCENE & set(names):
        compile_scene()
    bad = 0
    for n in names:
        t0 = time.time()
        err = CASES[n]()
        print(f"{'FAIL' if err else 'PASS'} {n} ({time.time() - t0:.1f}s){': ' + err if err else ''}", flush=True)
        bad += bool(err)
    sys.exit(1 if bad else 0)
