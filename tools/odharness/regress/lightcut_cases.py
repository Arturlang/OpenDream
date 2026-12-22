"""PERF-47 (e): the engine light's per-frame source gathering and other levels' windows (scenes/lightcut)."""
import os
import time

import numpy as np
from PIL import Image


def _frame(p):
    d = p.dir / "framedump"
    for f in d.glob("*.png"):
        f.unlink()
    p.framedump(1, 1)
    files = sorted(d.glob("*.png"))
    return np.asarray(Image.open(files[-1]).convert("RGB"), dtype=np.int16) if files else None


def _count(log, text):
    return log.read_text(encoding="utf-8", errors="replace").count(text) if log.exists() else 0


def _run(p, server_log, verb, text, secs=10):
    """A scene verb, then wait for its log line (one more than before)"""
    log = server_log()
    had = _count(log, text)
    p.command(verb)
    deadline = time.time() + secs
    while time.time() < deadline:
        if _count(log, text) > had:
            return True
        time.sleep(0.05)
    return False


def _start(case, odh, Probe):
    p = Probe("odprobe", timeout=20)
    odh("scene", "lightcut", 352, 352, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    p.set_cvar("opendream.perf_display", 0)
    p.set_cvar("opendream.engine_lighting", "true")
    p.framewatch(20)
    return p


def _diff(a, b):
    if a is None or b is None:
        return None
    return int(np.abs(a - b).max())


def run_levelmemo(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/lightcut: an opaque obj comes and goes 10 times in the reach of lamps of both levels; each scan checks
    the windows of every source of the other level again. With the level memo (probe levelmemo) each tile of the other
    level is read once a build: level tiles read a level build under a third of the reads without it (LEVELMEMO_OLD=1,
    probe "levelmemo off", fails). The picture is the same, bit for bit, with it off."""
    fails = []
    old = os.environ.get("LEVELMEMO_OLD") == "1"
    try:
        p = _start(case, odh, Probe)
        per = {}
        frames = {}
        # The mode under test last: its numbers are the ones judged
        for mode in (("on", "off") if old else ("off", "on")):
            p.send("levelmemo", mode)
            a = p.send("levelmemo", "get")
            la = p.send("lightparts")
            _run(p, server_log, "blink 10", "LIGHTCUT blink done")
            p.framewatch(4)
            b = p.send("levelmemo", "get")
            lb = p.send("lightparts")
            builds = max(1, b["level_builds"] - a["level_builds"])
            reads = (b["level_tile_reads"] - a["level_tile_reads"]) / builds
            sums = (lb["stage_ms"][3] - la["stage_ms"][3]) / max(1, lb["stage_counts"][3] - la["stage_counts"][3])
            per[mode] = reads
            print(f"  {case}: memo {mode}: {builds} level builds, {reads:.0f} level tiles read a build, "
                  f"{sums:.3f} ms of sums a field build")
            frames[mode] = _frame(p)
            # A step makes the field and tile box move: builds with the mode too
            _run(p, server_log, "step_to east", "LIGHTCUT step east")
            _run(p, server_log, "blink 1", "LIGHTCUT blink done")
            p.framewatch(30)
            frames[mode + "step"] = _frame(p)
            _run(p, server_log, "step_to west", "LIGHTCUT step west")
            p.framewatch(30)
        judged, other = ("off", "on") if old else ("on", "off")
        if max(per.values()) <= 0:
            fails.append(f"{case}: no level tiles read (the scene made no level builds)")
        elif per[judged] >= max(per.values()) / 3:
            fails.append(f"{case}: {per[judged]:.0f} level tiles read a level build with the memo {judged}, "
                         f"{per[other]:.0f} with it {other} (want under a third of the most)")
        for k in ("", "step"):
            d = _diff(frames["on" + k], frames["off" + k])
            print(f"  {case}: picture memo on / off{' after a step' if k else ''}: largest difference {d}")
            if d != 0:
                fails.append(f"{case}: the picture with the level memo differs from the one without ({d})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("levelmemo", "on")
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails


def run_lightmeasure(case, golden, odh, Probe, ProbeError, server_log):
    """Measure only (not in the suite): light stages and gather parts standing and while a blocker blinks"""
    p = _start(case, odh, Probe)
    for what, verb in (("stand", None), ("blink", "blink 20")):
        a = p.send("lightparts")
        fa = p.send("status")["frames_rendered"]
        t0 = time.time()
        if verb:
            _run(p, server_log, verb, "LIGHTCUT blink done")
        else:
            time.sleep(3)
        b = p.send("lightparts")
        fb = p.send("status")["frames_rendered"]
        secs = time.time() - t0
        st = [round(y - x, 2) for x, y in zip(a["stage_ms"], b["stage_ms"])]
        sc = [y - x for x, y in zip(a["stage_counts"], b["stage_counts"])]
        ga = [round(y - x, 2) for x, y in zip(a["gather_ms"], b["gather_ms"])]
        pc = [y - x for x, y in zip(a["counts"], b["counts"])]
        pm = [round(y - x, 2) for x, y in zip(a["ms"], b["ms"])]
        why = [y - x for x, y in zip(a["why"], b["why"])]
        print(f"  {what}: {secs:.1f} s, drawn {fb - fa}, updates {sc[0]}, field builds {sc[3]}, why {why}")
        print(f"    stage ms {st}")
        print(f"    gather ms [lookup, own, levels, sort] {ga}")
        print(f"    parts ms [check own, check level, rebuild own, rebuild level, finish] {pm} counts {pc}")
    p.set_cvar("opendream.engine_lighting", "false")
    return []
