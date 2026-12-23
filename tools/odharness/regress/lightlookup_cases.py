"""Cases for caching the engine light's lookups, using scenes/lightcut."""
import os
import time

from lightcut_cases import _diff, _frame, _run, _start, light_defaults

EVENTS = (("lampmove 3", "LIGHTCUT lampmove done"), ("lampset 3", "LIGHTCUT lampset done"),
          ("lampnew 1", "LIGHTCUT lampnew 1"), ("lampnew 0", "LIGHTCUT lampnew 0"),
          ("carry 1", "LIGHTCUT carry 1"), ("takebag 1", "LIGHTCUT bag 1"),
          ("step_to east", "LIGHTCUT step east"), ("step_to north", "LIGHTCUT step north"),
          ("step_to south", "LIGHTCUT step south"), ("step_to west", "LIGHTCUT step west"),
          ("takebag 0", "LIGHTCUT bag 0"), ("carry 0", "LIGHTCUT carry 0"), ("blink 2", "LIGHTCUT blink done"))


def _rate(p, secs):
    a = p.send("lightlookup")
    time.sleep(secs)
    b = p.send("lightlookup")
    frames = max(1, b["frames_rendered"] - a["frames_rendered"])
    return (b["made"] - a["made"]) / frames, (b["kept"] - a["kept"]) / frames


def run_lightlookup(case, golden, odh, Probe, ProbeError, server_log):
    """Light lookups must be reused while standing still. LIGHTLOOKUP_OLD=1 or LIGHTLOOKUP_BREAK=1 should make it fail."""
    fails = []
    old = os.environ.get("LIGHTLOOKUP_OLD") == "1"
    brk = os.environ.get("LIGHTLOOKUP_BREAK") == "1"
    keep = "off" if old else "on"
    try:
        p = _start("lightcut", odh, Probe)
        p.set_cvar("opendream.light_anim", "true")
        p.send("lightlookup", "keep", keep, "verify", "off", "break", "off")
        p.framewatch(10)
        made, kept = _rate(p, 2)
        print(f"  {case}: keep {keep}: lookups a drawn frame standing: {made:.2f} made, {kept:.2f} kept")
        if made >= 0.1:
            fails.append(f"{case}: {made:.2f} light lookups made a drawn frame standing (want under 0.1)")
        p.send("lightlookup", "keep", "on", "verify", "on", "break", "on" if brk else "off")
        p.send("lightgather", "keep", "on", "verify", "on")
        a, ga = p.send("lightlookup"), p.send("lightgather")
        for verb, text in EVENTS:
            _run(p, server_log, verb, text)
            p.framewatch(6)
        b, gb = p.send("lightlookup"), p.send("lightgather")
        d = {k: b[k] - a[k] for k in ("made", "kept", "diffs")}
        g = {k: gb[k] - ga[k] for k in ("made", "kept", "diffs")}
        print(f"  {case}: verify while lamps change, a bag is carried and the player steps: lookups {d}, gathers {g}")
        if d["diffs"] or g["diffs"]:
            fails.append(f"{case}: kept lists differed from fresh ones: lookups {d['diffs']}, gathers {g['diffs']}")
        if d["kept"] < 10:
            fails.append(f"{case}: only {d['kept']} lookups kept while the player stepped (want 10 or more)")
        p.send("lightlookup", "verify", "off", "break", "off")
        p.send("lightgather", "verify", "off")
        p.set_cvar("opendream.light_anim", "false")
        p.framewatch(10)
        on = _frame(p)
        p.send("lightlookup", "keep", "off")
        p.framewatch(10)
        off = _frame(p)
        diff = _diff(on, off)
        print(f"  {case}: picture kept / looked up: largest difference {diff}")
        if diff != 0:
            fails.append(f"{case}: the picture with kept lookups differs from fresh ones ({diff})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            light_defaults(p)
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails


def run_lookorder(case, golden, odh, Probe, ProbeError, server_log):
    """Sorting the lookups by uid may only change the picture by LOOKORDER_MAX (2 of 255 by default)"""
    fails = []
    limit = int(os.environ.get("LOOKORDER_MAX", "2"))
    try:
        p = _start("lightcut", odh, Probe)
        p.set_cvar("opendream.light_anim", "false")
        frames = {}
        for name, order, snap in (("today", "off", "off"), ("order", "on", "off"), ("new", "on", "on")):
            # Step back and forth to force fresh lookups and builds
            p.send("lightlookup", "keep", "off", "order", order, "snap", snap)
            _run(p, server_log, "step_to east", "LIGHTCUT step east")
            _run(p, server_log, "step_to west", "LIGHTCUT step west")
            p.framewatch(30)
            frames[name] = _frame(p)
        p.framewatch(30)
        again = _frame(p)
        for a, b in (("today", "order"), ("order", "new"), ("today", "new")):
            d = _diff(frames[a], frames[b])
            print(f"  {case}: picture {a} / {b}: largest channel difference {d}")
            if d is None or d > limit:
                fails.append(f"{case}: {a} / {b} differ by {d} (want at most {limit})")
        d = _diff(frames["new"], again)
        print(f"  {case}: new, two frames apart: largest difference {d}")
        if d != 0:
            fails.append(f"{case}: the picture with lists by id changed between frames ({d})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            light_defaults(p)
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails
