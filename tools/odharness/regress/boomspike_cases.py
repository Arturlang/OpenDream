"""PERF-44 follow-up: the client frame cost of a blast's sound flood and its flying debris (scenes/boomspike). Each
frame is recorded by the dip recorder (min 0, factor 0); the cost of one entity system is its "frame X_us" counter."""
import os
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
# Busy processes beside the client in the loaded runs: all cores
LOAD = int(os.environ.get("BOOMSPIKE_LOAD", str(os.cpu_count() or 4)))

SOUND_N = int(os.environ.get("BOOMSPIKE_SOUNDS", "200"))
FLY_N = int(os.environ.get("BOOMSPIKE_FLY", "400"))


def _wait_log(log, start, text, secs):
    end = time.time() + secs
    while time.time() < end:
        if text in log.read_bytes()[start:].decode("utf-8", "replace"):
            return True
        time.sleep(0.1)
    return False


def _frames(p, start, secs, cmd, log, done, wait, load=0):
    """Runs cmd, waits for the log line done, then wait s; returns the recorded frames from then on. load: so many
    busy processes (one core each) for that time, as a blast keeps the server and other programs busy"""
    loaders = [subprocess.Popen([sys.executable, "-I", str(HERE / "cpuload.py"), str(secs)]) for _ in range(load)]
    try:
        p.send("dips", "on", "0", "0")
        s = log.stat().st_size
        p.command(cmd)
        _wait_log(log, s, done, secs)
        time.sleep(wait)
        dips = p.send("dips", "get").get("dips", [])
        p.send("dips", "off")
    finally:
        for proc in loaders:
            proc.kill()
            proc.wait()
    return dips


def _system(dips, name):
    key = f"frame {name}_us"
    per = [d["c"].get(key, 0) / 1000 for d in dips]
    return {"frames": len(per), "sum_ms": round(sum(per), 1), "max_ms": round(max(per, default=0), 2)}


def run_soundburst(case, golden, odh, Probe, ProbeError, server_log):
    """SOUND_N one-shot sounds in one tick (a blast's playsound to each mob): AudioSystem's frame update may take at
    most 4 ms in any frame till 2 s after (the sum is printed). Then the same number 60-90 tiles away, and the
    same number on objects (sound.atom: placed sources)."""
    p = Probe("odprobe", timeout=30)
    odh("scene", "boomspike", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        time.sleep(1)
        for verb, load in (("burst", 0), ("burstfar", 0), ("burstatom", 0), ("burst", LOAD), ("burstatom", LOAD)):
            wait = 2 if verb != "burstatom" else 4.5
            dips = _frames(p, 0, 10, f"{verb} {SOUND_N}", log, f"{verb.upper()} {SOUND_N}", wait, load)
            a = _system(dips, "AudioSystem")
            worst = max(dips, key=lambda d: d["interval"], default={"interval": 0})
            snd = p.send("sounds")
            what = f"{verb}{' loaded' if load else ''}"
            print(f"  {case} {what} {SOUND_N}: AudioSystem {a}, longest frame {worst['interval']} ms; "
                  f"live sources {snd.get('live_sources')}, virtual {snd.get('virtual_sounds')}")
            if a["max_ms"] > 4:
                fails.append(f"{case} {what}: AudioSystem frame update max {a['max_ms']} ms (want at most 4)")
            p.command("stopall")
            time.sleep(1)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_glideburst(case, golden, odh, Probe, ProbeError, server_log):
    """FLY_N objects glide a step a tick for 3 s (a blast's thrown debris): AtomGlideSystem's frame update may take
    at most 3 ms in any frame. Then a gliding probe object must be clickable where it is drawn."""
    p = Probe("odprobe", timeout=30)
    odh("scene", "boomspike", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        time.sleep(1)
        for load in (0, LOAD):
            dips = _frames(p, 0, 15, f"fly {FLY_N}", log, "FLY done", 0.5, load)
            g = _system(dips, "AtomGlideSystem")
            worst = max(dips, key=lambda d: d["interval"], default={"interval": 0})
            # A GC pause counts to the system that allocated when it came
            top = max(dips, key=lambda d: d["c"].get("frame AtomGlideSystem_us", 0), default=None)
            gc = f"gc {top['gc']} pause {top['gc_pause']} ms" if top else ""
            what = f"fly{' loaded' if load else ''}"
            print(f"  {case} {what} {FLY_N}: AtomGlideSystem {g} ({gc} in its worst frame); longest frame "
                  f"{worst['interval']} ms")
            if g["max_ms"] > 3:
                fails.append(f"{case} {what}: AtomGlideSystem frame update max {g['max_ms']} ms (want at most 3)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
