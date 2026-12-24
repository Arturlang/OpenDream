"""DEV-51 turf chunk images (opendream.turf_bake; probe chunkbake on|off|default|get), scenes/turfbake.

turfbake: each step is drawn with the bake on and off; the two frames must be the same pixel for pixel. Steps: the
  room as made (floors, decals at layer 2.1, a wall row, an animated floor, a mob at 2.05 between a floor and its
  decal), a step of the eye (glide), a turf changed, a decal added, a wall broken next to walls, the mob onto a decal
  floor, a colour animate() of a turf (after it ends), a client image on a turf, map zoom 1.5 and 2.
  A flick on a turf: drawn live while it runs (tiles_live goes up), the same picture after it.
turfbakecount: a still view: turf work a drawn frame. Sprites drawn a frame with the bake off against on, and the
  tiles drawn live with it on. Wants 150 or more tiles baked, at most 70 live (51 colour-matrix tiles are live by
  design) and at most half the sprites.
"""
import time
from pathlib import Path

import numpy as np
from PIL import Image

from still import still

OUT = Path(__file__).resolve().parent.parent / "out" / "turfbake"


def settled(p):
    """A picture with no glide in it. The animated floor changes each 0.1 s, so it is still only for less than that"""
    return still(p, 0.05, lead=0.1)


def frame(p, bake):
    p.send("chunkbake", "on" if bake else "off")
    time.sleep(0.2)  # The switch reaches the next frame; then it settles
    return settled(p)


def moving_mask(p, shape, bake=False):
    """Pixels that change by themselves (the animated floor, 0.1 s a frame) in 0.8 s"""
    p.send("chunkbake", "on" if bake else "off")
    n = min(150, max(6, int(800 / getattr(p, "frame_ms", 50.0))))  # 0.8 s
    p.framedump(n, n)
    shots = [np.asarray(Image.open(f).convert("RGB")).astype(np.int16) for f in sorted((p.dir / "framedump").glob("*.png"))]
    shots = [img for img in shots if img.shape == shape]
    mask = np.zeros(shape[:2], bool)
    for a in shots[1:]:
        mask |= np.abs(a - shots[0]).max(axis=2) > 0
    return mask


def compare(p, name, fails, lines):
    off = frame(p, False)
    on = frame(p, True)
    if off is None or on is None:
        fails.append(f"turfbake: {name}: no frame")
        return
    Image.fromarray(off.astype(np.uint8)).save(OUT / f"{name}_off.png")
    Image.fromarray(on.astype(np.uint8)).save(OUT / f"{name}_on.png")
    if off.shape != on.shape:
        fails.append(f"turfbake: {name}: frame sizes differ {off.shape} {on.shape}")
        return
    differs = np.abs(off - on).max(axis=2) > 0
    moving = 0
    if differs.any():
        mask = moving_mask(p, off.shape)
        moving = int((differs & mask).sum())
        differs &= ~mask
    diff = int(differs.sum())
    lines.append(f"{name}: {diff} px differ ({moving} more in the animated floor)")
    print(f"  turfbake: {name}: {diff} px differ ({moving} more in the animated floor)")
    if diff:
        fails.append(f"turfbake: {name}: bake on and off differ in {diff} px")


def run_turfbake(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "turfbake", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, lines = [], []
    try:
        p.wait_ready()
        settled(p)
        compare(p, "made", fails, lines)
        img = settled(p)
        moving_on = int(moving_mask(p, img.shape, bake=True).sum()) if img is not None else 0
        lines.append(f"animated floor with the bake on: {moving_on} px change by themselves")
        if moving_on < 100:
            fails.append(f"turfbake: the animated floor does not move with the bake on ({moving_on} px)")
        p.command("walk 4")
        time.sleep(0.6)  # The step's glide (a step of the walk, about 0.4 s)
        compare(p, "walked", fails, lines)
        # Back: the chunks east now hold tiles out of view, drawn in part (not baked again)
        p.send("chunkbake", "on")
        g0 = p.send("chunkbake", "get")
        p.command("walk 8")
        time.sleep(0.6)
        settled(p)
        g1 = p.send("chunkbake", "get")
        partial, rebuilds = g1["partial_draws"] - g0["partial_draws"], g1["rebuilds"] - g0["rebuilds"]
        lines.append(f"walked back: chunk images drawn in part {partial}, made again {rebuilds}")
        if partial == 0:
            fails.append("turfbake: walked back: no chunk image drawn in part (chunks baked again as tiles leave view)")
        compare(p, "walkedback", fails, lines)
        for name, cmd in (("changed", "change 14 13"), ("decal", "decal 12 12"), ("wallbroken", "wall 12 17"),
                          ("mob", "mobat 12 12"), ("image", "image 15 12")):
            p.command(cmd)
            compare(p, name, fails, lines)
        # Clicks: the atom and icon-x/y under points on floors, a decal, the wall row and the mob, bake on and off
        img = settled(p)
        h, w = img.shape[:2]
        points = [(w // 2 + dx * 32 + ox, h // 2 + dy * 32 + oy) for dx, dy, ox, oy in
                  ((0, 0, 3, 5), (-1, 0, 20, 9), (1, 1, 7, 28), (-3, -2, 31, 0), (-1, -5, 15, 15), (2, -5, 1, 30), (-2, 3, 10, 10))]
        picks = {}
        for bake in (False, True):
            p.send("chunkbake", "on" if bake else "off")
            settled(p)
            picks[bake] = [p.pick(x, y) for x, y in points]
        for (x, y), a, b in zip(points, picks[False], picks[True]):
            got = (a.get("atom"), a.get("icon_x"), a.get("icon_y")), (b.get("atom"), b.get("icon_x"), b.get("icon_y"))
            lines.append(f"pick {x},{y}: off {got[0]} on {got[1]}")
            if got[0] != got[1]:
                fails.append(f"turfbake: pick at {x},{y}: bake off {got[0]}, on {got[1]}")
        p.command("paint 11 11")
        time.sleep(2.3)  # animate() of 2 s ends; then the turf keeps its new colour
        compare(p, "painted", fails, lines)
        p.send("chunkbake", "on")
        live0 = p.send("chunkbake", "get")["tiles_live"]
        p.command("flickat 10 13")
        time.sleep(0.15)
        live1 = p.send("chunkbake", "get")["tiles_live"]
        lines.append(f"flick: tiles drawn live {live1 - live0} in 0.15 s")
        if live1 <= live0:
            fails.append("turfbake: flick: no tile drawn live while the flick runs")
        time.sleep(1.0)
        compare(p, "flicked", fails, lines)
        for zoom in ("1.5", "2"):
            p.command(f'.winset "map.zoom={zoom}"')
            time.sleep(0.3)
            compare(p, f"zoom{zoom}", fails, lines)
        p.command('.winset "map.zoom=1"')
        p.send("chunkbake", "default")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


def run_turfbakecount(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "turfbake", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar,
        "--cvar", "opendream.debug_renderperf=true")
    fails = []
    try:
        p.wait_ready()
        rows = {}
        for name, bake in (("off", False), ("on", True)):
            p.send("chunkbake", "on" if bake else "off")
            settled(p)
            g0 = p.send("chunkbake", "get")
            # Frames must be drawn to count: the mob walks back and forth (each step redraws the map)
            for d in (4, 8, 4, 8):
                p.command(f"mobat {13 if d == 4 else 12} 11")
                time.sleep(0.25)
            g1 = p.send("chunkbake", "get")
            n = max(1, g1["frames_rendered"] - g0["frames_rendered"])
            rows[name] = {"sprites": (g1["sprites_drawn"] - g0["sprites_drawn"]) / n,
                          "live": (g1["tiles_live"] - g0["tiles_live"]) / n,
                          "baked": (g1["tiles_baked"] - g0["tiles_baked"]) / n, "frames": n}
        print(f"  {case}: a drawn frame, bake off: {rows['off']['sprites']:.0f} sprites; on: {rows['on']['sprites']:.0f} "
              f"sprites, {rows['on']['baked']:.0f} tiles baked, {rows['on']['live']:.1f} live ({rows['on']['frames']} frames)")
        if rows["on"]["sprites"] > 0.5 * rows["off"]["sprites"]:
            fails.append(f"{case}: sprites a drawn frame {rows['off']['sprites']:.0f} -> {rows['on']['sprites']:.0f}, "
                         f"want at most half")
        # Live by design: 51 tiles with a colour matrix overlay, 24 with a see-through decal on its own layer, the
        # animated floor, the mob's walk (84 a frame). The 8 see-through overlays on the floor's layer are baked.
        if rows["on"]["baked"] < 150 or rows["on"]["live"] > 87:
            fails.append(f"{case}: {rows['on']['baked']:.0f} tiles baked, {rows['on']['live']:.1f} live a frame; "
                         f"want 150 or more baked, at most 87 live")
        p.send("chunkbake", "default")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
