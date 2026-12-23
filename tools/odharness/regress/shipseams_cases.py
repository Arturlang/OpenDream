"""scenes/shipseams: a white ship of 9x9 floor tiles over a blue host, seen from on board: a pixel of another colour inside
the hull, or off it, is a seam between two tiles."""
import math
import os
from pathlib import Path

import numpy as np
from PIL import Image

from light_cases import settled
from lightcut_cases import light_defaults

OUT = Path(__file__).resolve().parent.parent / "out" / "shipseams"
VIEW_TILES = 15
HALF = 4.5  # tiles, half the ship
INSET = 0.15  # tiles left out on both sides of the hull's edge (its fade)


def _half_pixel(a, b, low):
    """The first angle over low degrees that puts the tile corner a, b half tiles from the ship's middle on half a pixel"""
    size, turn = 16 * math.hypot(a, b), math.degrees(math.atan2(b, a))
    places = (math.degrees(math.acos((n + 0.5) / size)) - turn for n in range(-int(size), int(size)))
    return min(angle for angle in places if angle > low)


# Near the quarter turns, near 45, one between, and where a corner of four tiles is on half a pixel: each tile rounded it
# by itself, and a black wedge opened along the tile's edge
HALF_PIXEL = tuple(_half_pixel(a, b, low) for a, b, low in ((3, 1, 8), (5, 3, 21), (7, 5, 38), (5, 1, 52), (7, 3, 66), (7, 1, 80)))
ANGLES = (0.3, 33, 44.7, 45, 88.6, 254.2) + HALF_PIXEL
SWEEP = (0.02, 0.05, 0.1, 0.3, 1, 7.3, 15, 28, 31, 33, 37.4, 41, 44.7, 45, 46, 60, 88.6, 90.05, 90.4, 123.7, 179.5, 211, 254.2, 315)
MODES = (("ship up", 0), ("world up", 1))


def _seams(img, angle):
    """Pixels inside the hull not white, off it not blue, and dark on the hull's edge; angle: the ship's on screen"""
    h, w = img.shape[:2]
    t = min(w, h) / VIEW_TILES
    ys, xs = np.mgrid[0:h, 0:w]
    dx, dy = (xs + 0.5 - w / 2) / t, (h / 2 - ys - 0.5) / t
    c, s = math.cos(math.radians(angle)), math.sin(math.radians(angle))
    far = np.maximum(np.abs(dx * c + dy * s), np.abs(-dx * s + dy * c))
    view = (np.abs(dx) < VIEW_TILES / 2 - 0.2) & (np.abs(dy) < VIEW_TILES / 2 - 0.2)
    inside, outside = view & (far < HALF - INSET), view & (far > HALF + INSET)
    r, b = img[..., 0], img[..., 2]
    ship = inside & (r < 200)
    host = outside & (b < 200)
    edge = view & ~inside & ~outside & (b < 200)
    return {"ship": int(ship.sum()), "ship_host_shows": int((ship & (b > 200)).sum()), "host": int(host.sum()), "edge": int(edge.sum())}


def run_shipseams(case, golden, odh, Probe, ProbeError):
    """The ship swept through ANGLES (SHIPSEAMS_SWEEP=1: SWEEP) at places between tiles, player on board; Ship up and World up; Smooth rotations off
    and on; plain, and with the engine light and the Line of sight shading: no seam in the ship or the host. Before: 1 px
    holes and lines with Smooth rotations off, most near 45 degrees;
    black wedges between tiles and dark hull pixels with both. SHIPSEAMS_WINDOW: the window's height (519)."""
    OUT.mkdir(parents=True, exist_ok=True)
    fails, lines = [], []
    angles = SWEEP if os.environ.get("SHIPSEAMS_SWEEP") == "1" else ANGLES
    height = int(os.environ.get("SHIPSEAMS_WINDOW", "519"))
    p = Probe("odprobe", timeout=20)
    odh("scene", "shipseams", height - 23, height, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        light_defaults(p)
        p.set_cvar("opendream.perf_display", 0)
        for lit in (0, 1):
            p.set_cvar("opendream.engine_lighting", "true" if lit else "false")
            p.set_cvar("opendream.sight_picture", "true" if lit else "false")
            p.command(f"lit {lit}")
            for smooth in ("false", "true"):
                p.set_cvar("opendream.smooth_rotate", smooth)
                for mode, camera in MODES[1:] if lit else MODES:
                    p.set_cvar("opendream.shuttle_camera", camera)
                    label = f"{'lit' if lit else 'plain'}, smooth {'on' if smooth == 'true' else 'off'}, {mode}"
                    bad = {}
                    for i, angle in enumerate(angles):
                        p.command(f"pose {angle} {i * 0.37 % 1:.3f} {i * 0.61 % 1:.3f}")
                        img = settled(p)
                        if img is None:
                            fails.append(f"{case}: {label}: {angle}: no frame")
                            continue
                        got = _seams(img, angle if camera else 0)
                        if got["ship"] or got["host"] or got["edge"]:
                            bad[round(angle, 3)] = got
                            name = f"{'lit' if lit else 'plain'}_{smooth}_{camera}_{angle:.3f}.png"
                            Image.fromarray(img.astype(np.uint8)).save(OUT / name)
                    lines.append(f"{label}: {len(bad)} of {len(angles)} angles with seams: {bad}")
                    print(f"  {case}: {lines[-1]}", flush=True)
                    if bad:
                        fails.append(f"{case}: {label}: seams at {', '.join(map(str, bad))} degrees")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
        try:
            for cvar, value in (("engine_lighting", "false"), ("sight_picture", "false"), ("smooth_rotate", "false"),
                                ("shuttle_camera", 0)):
                p.set_cvar(f"opendream.{cvar}", value)
        except Exception:
            pass
    return fails
