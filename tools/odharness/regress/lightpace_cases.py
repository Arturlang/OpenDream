"""PERF-19: the engine light while pacing beside a multi-z hole (scenes/lightpace)."""
import os
import time
from pathlib import Path

import numpy as np
from PIL import Image

OUT = Path(__file__).resolve().parent.parent / "out"


def _frame(p):
    d = p.dir / "framedump"
    for f in d.glob("*.png"):
        f.unlink()
    p.framedump(1, 1)
    files = sorted(d.glob("*.png"))
    return np.asarray(Image.open(files[-1]).convert("RGB"), dtype=np.int16) if files else None


def run_lightpace(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/lightpace: two linked levels, a 4x4 hole, lamps on both, the player paces 3 tiles beside the hole. While
    pacing no light layer may scan its tiles again (the tile box is kept while it holds the tiles needed; before, each
    step over a box edge scanned and checked every source's window, other levels' too: 4-6 ms dips on /tg/). Then the
    picture with the box kept equals the picture with the box made as before (probe "lightrule hold off"), standing at
    two places. LIGHTPACE_OLD=1: hold off while pacing (failing first)."""
    p = Probe("odprobe", timeout=15)
    odh("scene", case, 640, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("LIGHTPACE_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", "1")
        p.set_cvar("opendream.light_anim", "false")
        p.send("lightrule", "hold", "off" if old else "on")
        p.framewatch(10)
        p.command("pace 20")
        time.sleep(1.5)  # the first steps make the boxes: count after them
        a = p.send("lightparts")
        time.sleep(3)  # 12 steps, about 4 over a box edge before; no event to wait on
        b = p.send("lightparts")
        scans = b["scans"] - a["scans"]
        checks = sum(y - x for x, y in zip(a["counts"][:2], b["counts"][:2]))
        print(f"  {case}: pacing 3 s: light scans {scans}, source window checks {checks}, builds "
              f"{b['builds'] - a['builds']}")
        if scans:
            fails.append(f"{case}: pacing beside the hole made {scans} light scans and {checks} window checks (want 0)")
        p.command("halt")
        p.send("lightrule", "hold", "on")
        for spot in range(2):
            if spot:
                p.command("pace 1")
                time.sleep(2)  # 6 steps of 0.25 s
            p.framewatch(20)
            kept = _frame(p)
            p.send("lightrule", "hold", "off")
            p.framewatch(20)
            made = _frame(p)
            p.send("lightrule", "hold", "on")
            if kept is None or made is None:
                fails.append(f"{case}: no frame")
                continue
            diff = int(np.abs(kept - made).max())
            print(f"  {case}: place {spot}: largest pixel difference kept box / box as before {diff}")
            if diff > 1:
                Image.fromarray(np.uint8(kept)).save(OUT / f"{case}_kept{spot}.png")
                Image.fromarray(np.uint8(made)).save(OUT / f"{case}_made{spot}.png")
                fails.append(f"{case}: place {spot}: the kept box changes the picture (largest difference {diff}; "
                             f"out/{case}_kept{spot}.png, _made{spot}.png)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("lightrule", "hold", "on")
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails
