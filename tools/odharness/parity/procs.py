"""Ports and processes of the parity harness. They are separate from odh.py's scene ports and state, so a
parity run and other odh.py work (or another agent) can run at the same time. stop() kills only the
processes this harness started, by PID."""
import os, subprocess, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import odh  # noqa: E402

OD_PORT, OD_TOPIC, BY_PORT = (p + 40 * odh.SLOT for p in (26420, 26421, 26020))
# Slots 3-5 put BY_PORT in a Windows excluded TCP range (26126-26225): ODH_BY_PORT gives another one
BY_PORT = int(os.environ.get("ODH_BY_PORT", BY_PORT))
STATE = odh.state_file(HERE / "state.json")
KEYS = ("od_server", "by_server", "od_client", "by_client")


# PIDs started in this process, also when the state file write failed: stop() kills them (HARNESS-9)
STARTED = set()


def load():
    return odh.read_state(STATE)


def started(pid):
    """Note a process this harness started before anything else can fail"""
    STARTED.add(pid)


def kill_started():
    """Kill what this process started (an atexit for runners that leave nothing behind)"""
    for p in STARTED:
        if odh.alive(p):
            odh.kill(p)
    STARTED.clear()


def remember(key, pid):
    STARTED.add(pid)
    s = load()
    s[key] = pid
    odh.write_state(STATE, s)


def pid(key):
    return load().get(key)


def stop():
    s = load()
    for p in {s.pop(k, None) for k in KEYS} | STARTED:
        if p and odh.alive(p):
            subprocess.run(["taskkill", "/PID", str(p), "/F"], capture_output=True)
    STARTED.clear()
    odh.write_state(STATE, s)
    for p in orphans():
        subprocess.run(["taskkill", "/PID", str(p), "/F"], capture_output=True)


def orphans():
    """Engine processes on this harness's ports that state.json lost, e.g. after a killed run. Only this harness
    uses these ports, so this never matches odh.py work or another agent's engines."""
    marks = [f"net.port={OD_PORT}", f"udp://127.0.0.1:{OD_PORT}", f" {BY_PORT} ", f"127.0.0.1:{BY_PORT}"]
    ps = ("Get-CimInstance Win32_Process | Where-Object { $_.Name -match '^(OpenDreamClient|OpenDreamServer|dreamdaemon|dreamseeker)\\.exe$' }"
          " | ForEach-Object { \"$($_.ProcessId)`t$($_.CommandLine)\" }")
    r = subprocess.run(["pwsh", "-NoProfile", "-Command", ps], capture_output=True, text=True, encoding="utf-8", errors="replace")
    out = []
    for line in r.stdout.split("\n"):
        pid, _, cmd = line.strip().partition("\t")
        if pid.isdigit() and any(m in cmd + " " for m in marks):
            out.append(int(pid))
    return out
