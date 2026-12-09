"""Checks of the harness itself. python -I harness_check.py [case ...]   (ODH_SLOT; prints PASS/FAIL, exit 0 or 1)
  failed_play  play whose client start fails stops the server it started (HARNESS-2)
  logcap       a server whose log passes ODH_LOG_CAP_MB is stopped (HARNESS-6)
  slots        stop all on one slot stops all of that slot (--reuse scenes too) and nothing of another (HARNESS-8)
  badjson      a missing, empty or bad opendream.json_path: one fatal line, exit code 1, no NRE (MISC-44)
  oldjson      a json from another DMCompiler: one fatal line (compile again), exit code 1 (LOG-3)"""
import json, os, shutil, subprocess, sys, tempfile, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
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


CASES = {"failed_play": case_failed_play, "logcap": case_logcap, "slots": case_slots, "badjson": case_badjson,
         "oldjson": case_oldjson}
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
