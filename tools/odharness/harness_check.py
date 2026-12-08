"""Checks of the harness itself. python -I harness_check.py [case ...]   (ODH_SLOT; prints PASS/FAIL, exit 0 or 1)
  failed_play  play whose client start fails stops the server it started (HARNESS-2)
  logcap       a server whose log passes ODH_LOG_CAP_MB is stopped (HARNESS-6)"""
import os, subprocess, sys, time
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


CASES = {"failed_play": case_failed_play, "logcap": case_logcap}

if __name__ == "__main__":
    names = sys.argv[1:] or list(CASES)
    compile_scene()
    bad = 0
    for n in names:
        t0 = time.time()
        err = CASES[n]()
        print(f"{'FAIL' if err else 'PASS'} {n} ({time.time() - t0:.1f}s){': ' + err if err else ''}", flush=True)
        bad += bool(err)
    sys.exit(1 if bad else 0)
