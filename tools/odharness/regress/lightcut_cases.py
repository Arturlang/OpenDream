"""Cases for caching the engine light's sources and the tiles of other levels, using scenes/lightcut."""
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
    """Runs a verb and waits for its line in the server log"""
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
    """Resets every light switch these cases use. light_anim is archived, so it would stick around otherwise."""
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
    """Caching the other level's tiles must cut the reads to under a third. LEVELMEMO_OLD=1 should make it fail."""
    fails = []
    old = os.environ.get("LEVELMEMO_OLD") == "1"
    try:
        p = _start("lightcut", odh, Probe)
        # Stop the pulsing lamp so that separate frames can be compared
        p.set_cvar("opendream.light_anim", "false")
        per = {}
        frames = {}
        # Run the mode being tested last, since that's the one the checks below look at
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
            # Taking a step moves the light field, which forces a rebuild with this mode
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
    """How many light gathers were made per layer update over secs of standing still"""
    a = p.send("lightgather")
    la = p.send("lightparts")
    time.sleep(secs)
    b = p.send("lightgather")
    lb = p.send("lightparts")
    updates = max(1, lb["stage_counts"][0] - la["stage_counts"][0])
    return (b["made"] - a["made"]) / updates, updates


def run_lightholdfield(case, golden, odh, Probe, ProbeError, server_log):
    """A walk reuses the light of the tiles around the view, and the pictures are the same as without that.
    LIGHTHOLD_OLD=1 should make it fail."""
    fails = []
    steps = ["east"] * 6 + ["north"] * 2 + ["west"] * 6 + ["south"] * 2
    use = "false" if os.environ.get("LIGHTHOLD_OLD") == "1" else "true"
    try:
        p = _start("lightcut", odh, Probe)
        p.set_cvar("opendream.light_anim", "false")
        shots, builds = {}, {}
        for hold in (use, "false"):
            p.set_cvar("opendream.engine_light_hold_field", hold)
            time.sleep(0.6)
            p.framewatch(10)
            a = p.send("status")["light_builds"]
            pictures = [_frame(p)]
            for step in steps:
                _run(p, server_log, f"step_to {step}", f"LIGHTCUT step {step}")
                time.sleep(0.7)  # The glide and the pad for it
                pictures.append(_frame(p))
            builds[len(builds)] = p.send("status")["light_builds"] - a
            shots[len(builds)] = pictures
        worst = [_diff(a, b) for a, b in zip(shots[1], shots[2])]
        print(f"  {case}: {len(steps)} steps: {builds[0]} light builds, {builds[1]} without; largest difference {max(worst)}")
        if max(worst):
            fails.append(f"{case}: pictures differ at steps {[i for i, d in enumerate(worst) if d]}: {worst}")
        if builds[0] * 2 > builds[1]:
            fails.append(f"{case}: {builds[0]} light builds, {builds[1]} without reuse (want half or less)")
        if any(_diff(shots[1][0], x) == 0 for x in shots[1][3:5]):
            fails.append(f"{case}: the view didn't move")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.set_cvar("opendream.engine_light_hold_field", "true")
            light_defaults(p)
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:  # noqa: BLE001 - the client may be gone
            pass
    return fails


def run_lightgather(case, golden, odh, Probe, ProbeError, server_log):
    """Light sources must be reused while nothing changes. LIGHTGATHER_OLD=1 should make it fail."""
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
