"""PERF-47: kept sprite lists (DreamViewOverlay.SpriteCache) on still views."""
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


def _green(img):
    return int(((img[:, :, 1] > 150) & (img[:, :, 0] < 100) & (img[:, :, 2] < 100)).sum())


def _misses(p, frames):
    a = p.send("status")
    p.framewatch(frames)
    b = p.send("status")
    drawn = max(1, b["frames_rendered"] - a["frames_rendered"])
    return (b["sprite_cache_misses"] - a["sprite_cache_misses"]) / drawn, drawn


def run_emptylists(case, golden, odh, Probe, ProbeError):
    """scenes/emptylists: a "light" obj on each of 1200 turfs whose icon file the engine light hides (/tg/'s lighting
    objects), view 34x30, the eye still, one crate animating (each frame is drawn). With engine lighting on the light
    objs make no sprites; their lists must be kept: sprite cache misses a drawn frame under 5 (before: one for each
    light obj, ~1200: EMPTYLISTS_OLD=1, probe "missreasons empty off", fails). The picture equals the one with the
    cache off; engine lighting off shows the light objs again at once (kept empty lists are not stale), on hides them."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 560, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old = os.environ.get("EMPTYLISTS_OLD") == "1"
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.send("missreasons", "empty", "off" if old else "on")
        p.set_cvar("opendream.sprite_cache", "false")
        p.framewatch(3)
        p.set_cvar("opendream.sprite_cache", "true")
        p.set_cvar("opendream.engine_lighting", "true")
        p.framewatch(30)
        per, drawn = _misses(p, 60)
        print(f"  {case}: still, engine lighting on: {per:.1f} sprite cache misses a drawn frame ({drawn} drawn)")
        if per >= 5:
            fails.append(f"{case}: {per:.1f} sprite cache misses a drawn frame standing still (want under 5)")
        on = _frame(p)
        p.set_cvar("opendream.sprite_cache", "false")
        p.framewatch(5)
        off = _frame(p)
        p.set_cvar("opendream.sprite_cache", "true")
        if on is None or off is None:
            fails.append(f"{case}: no frame")
        else:
            diff = int(np.abs(on - off).max())
            print(f"  {case}: picture cache on / off: largest difference {diff}; green px {_green(on)}")
            if diff > 2:
                Image.fromarray(np.uint8(on)).save(OUT / f"{case}_on.png")
                fails.append(f"{case}: the picture with the cache differs from the one without (largest {diff})")
        # The kept empty lists must not hide the light objs when they are drawn again
        p.set_cvar("opendream.engine_lighting", "false")
        p.framewatch(5)
        shown = _frame(p)
        p.set_cvar("opendream.engine_lighting", "true")
        p.framewatch(5)
        hidden = _frame(p)
        gs, gh = _green(shown), _green(hidden)
        print(f"  {case}: green px engine lighting off {gs}, on again {gh}")
        if gs < 50000 or gh > 5000:
            fails.append(f"{case}: light objs with engine lighting off / on: {gs} / {gh} green px (want many / few)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("missreasons", "empty", "on")
            p.set_cvar("opendream.engine_lighting", "false")
        except Exception:
            pass
    return fails
