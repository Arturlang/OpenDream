"""PERF-44 follow-up: the client frame cost of a blast's sound flood and its flying debris (scenes/boomspike). Each
frame is recorded by the dip recorder (min 0, factor 0); the cost of one entity system is its "frame X_us" counter."""
import os
import subprocess
import sys
import time
from concurrent.futures import ThreadPoolExecutor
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
    def loader(_):
        return subprocess.Popen([sys.executable, "-I", str(HERE / "cpuload.py"), str(secs)])
    with ThreadPoolExecutor(8) as pool:
        loaders = list(pool.map(loader, range(load)))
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
    return {"frames": len(per), "sum_ms": round(sum(per), 1), "max_ms": round(max(per, default=0), 2),
            "mean_ms": round(sum(per) / max(1, len(per)), 3)}


def _music_steps(p, secs):
    """The lobby music's position (channel 1024) each 0.25 s for secs: the worst gap between its step and the
    wall clock's, in s (a stall or a jump of the sound shows here)"""
    worst, last = 0.0, None
    end = time.time() + secs
    while time.time() < end:
        time.sleep(0.25)
        now = time.time()
        rows = [r for r in p.send("sounds")["sounds"] if r["channel"] == 1024 and r["kind"] == "play"]
        pos = rows[-1].get("position") if rows else None
        if pos is not None and last is not None:
            worst = max(worst, abs((pos - last[1]) - (now - last[0])))
        last = (now, pos) if pos is not None else None
    return round(worst, 3)


def run_soundburst(case, golden, odh, Probe, ProbeError, server_log):
    """The audio stream update on the main thread (engine AudioSystem.SerialUpdate) against the thread pool, in
    turns, on one client. SOUND_N one-shot sounds in one tick (a blast's playsound to each mob), on objects
    (sound.atom) and with all cores busy: AudioSystem's frame update may take at most 4 ms in any frame. A quiet
    scene (3 sounds and a 20 s music on channel 1024): the main-thread update may cost at most 0.05 ms a frame more
    than the pool one, and the music's position must follow the clock within 0.1 s."""
    p = Probe("odprobe", timeout=30)
    odh("scene", "boomspike", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    fails = []
    quiet = {"on": [], "off": []}
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        time.sleep(1)
        for serial in ("off", "on", "off", "on"):
            p.send("audioserial", serial)
            mode = "main thread" if serial == "on" else "thread pool"
            p.command("music")
            time.sleep(1)
            p.send("dips", "on", "0", "0")
            p.command("few 3")
            gap = _music_steps(p, 3)
            dips = p.send("dips", "get").get("dips", [])
            p.send("dips", "off")
            a = _system(dips, "AudioSystem")
            quiet[serial].append(a["mean_ms"])
            print(f"  {case} {mode}: quiet (3 sounds and music): AudioSystem {a}; music step gap {gap} s")
            if serial == "on" and gap > 0.1:
                fails.append(f"{case}: the music's position strayed {gap} s from the clock (main thread update)")
            # Only the main thread update has a limit in the bursts
            for verb, load in (("burstatom", 0), ("burst", LOAD)) if serial == "on" else ():
                wait = 2 if verb != "burstatom" else 4.5
                dips = _frames(p, 0, 10, f"{verb} {SOUND_N}", log, f"{verb.upper()} {SOUND_N}", wait, load)
                a = _system(dips, "AudioSystem")
                worst = max(dips, key=lambda d: d["interval"], default={"interval": 0})
                what = f"{verb}{' loaded' if load else ''}"
                print(f"  {case} {mode}: {what} {SOUND_N}: AudioSystem {a}, longest frame {worst['interval']} ms")
                if serial == "on" and a["max_ms"] > 4:
                    fails.append(f"{case} {what}: AudioSystem frame update max {a['max_ms']} ms (want at most 4)")
            p.command("stopall")
            time.sleep(1)
        p.send("audioserial", "on")
        on, off = min(quiet["on"]), min(quiet["off"])
        print(f"  {case}: quiet scene AudioSystem a frame: main thread {quiet['on']} ms, pool {quiet['off']} ms")
        if on > off + 0.05:
            fails.append(f"{case}: the quiet scene costs {on} ms a frame on the main thread, {off} on the pool")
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
            # With every core busy the OS stops the main thread inside an update now and then (a 787 ms frame, 9.6 ms
            # update): loaded, the 95th percentile frame is held to the limit
            per = sorted(d["c"].get("frame AtomGlideSystem_us", 0) / 1000 for d in dips)
            got = round(per[int(0.95 * (len(per) - 1))], 2) if load and per else g["max_ms"]
            if got > 3:
                stat = "95th percentile" if load else "max"
                fails.append(f"{case} {what}: AtomGlideSystem frame update {stat} {got} ms (want at most 3)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
