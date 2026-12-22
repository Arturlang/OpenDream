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


def light_defaults(p):
    """Every light switch these cases set back to its default (light_anim is an archived cvar: it outlives the client)"""
    p.send("lightlookup", "keep", "on", "verify", "off", "order", "on", "snap", "on", "break", "off")
    p.send("lightgather", "keep", "on", "verify", "off")
    p.send("levelmemo", "on")
    p.set_cvar("opendream.light_anim", "true")


def _start(scene, odh, Probe):
    p = Probe("odprobe", timeout=20)
    odh("scene", scene, 352, 352, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    light_defaults(p)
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
        p = _start("lightcut", odh, Probe)
        # The pulsing lamp still: frames taken apart must match
        p.set_cvar("opendream.light_anim", "false")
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
            light_defaults(p)
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails


def _gather_rate(p, secs):
    """Light source gathers made a layer update over secs standing"""
    a = p.send("lightgather")
    la = p.send("lightparts")
    time.sleep(secs)
    b = p.send("lightgather")
    lb = p.send("lightparts")
    updates = max(1, lb["stage_counts"][0] - la["stage_counts"][0])
    return (b["made"] - a["made"]) / updates, updates


def run_lightgather(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/lightcut (about 120 lamps on two linked levels, one pulsing): a light layer's sources are kept while no
    light changed, came, went or moved and the lookups, levels and field box are the same: standing, gathers made a
    layer update under 0.1 (before: one each; LIGHTGATHER_OLD=1, probe "lightgather keep off", fails). With verify on,
    each kept list is compared with a fresh gather in every frame while lamps move, change, come, go, are carried and
    the player steps: no difference. The picture is the same, bit for bit, with it off."""
    fails = []
    old = os.environ.get("LIGHTGATHER_OLD") == "1"
    keep = "off" if old else "on"
    try:
        p = _start("lightcut", odh, Probe)
        p.set_cvar("opendream.light_anim", "true")
        p.send("lightgather", "keep", keep, "verify", "off")
        p.framewatch(10)
        made, updates = _gather_rate(p, 2)
        print(f"  {case}: keep {keep}: {made:.2f} gathers made a layer update ({updates} updates standing)")
        if made >= 0.1:
            fails.append(f"{case}: {made:.2f} light source gathers made a layer update standing (want under 0.1)")
        p.send("lightgather", "keep", "on", "verify", "on")
        a = p.send("lightgather")
        for verb, text in (("lampmove 3", "LIGHTCUT lampmove done"), ("lampset 3", "LIGHTCUT lampset done"),
                           ("lampnew 1", "LIGHTCUT lampnew 1"), ("lampnew 0", "LIGHTCUT lampnew 0"),
                           ("carry 1", "LIGHTCUT carry 1"), ("step_to east", "LIGHTCUT step east"),
                           ("step_to west", "LIGHTCUT step west"), ("carry 0", "LIGHTCUT carry 0"),
                           ("blink 2", "LIGHTCUT blink done")):
            _run(p, server_log, verb, text)
            p.framewatch(6)
        b = p.send("lightgather")
        d = {k: b[k] - a[k] for k in ("made", "kept", "diffs")}
        print(f"  {case}: verify while lamps change and the player steps: {d}")
        if d["diffs"]:
            fails.append(f"{case}: {d['diffs']} kept source lists differed from a fresh gather")
        if d["made"] < 9 or d["kept"] < 10:
            fails.append(f"{case}: the changes made {d['made']} gathers and kept {d['kept']} (want 9 or more and 10 or more)")
        p.send("lightgather", "keep", "on", "verify", "off")
        p.set_cvar("opendream.light_anim", "false")
        p.framewatch(10)
        on = _frame(p)
        p.send("lightgather", "keep", "off")
        p.framewatch(10)
        off = _frame(p)
        diff = _diff(on, off)
        print(f"  {case}: picture kept / gathered: largest difference {diff}")
        if diff != 0:
            fails.append(f"{case}: the picture with kept sources differs from gathered ones ({diff})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            light_defaults(p)
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails
