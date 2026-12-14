"""Client case lightfx: engine light effects of wave 1, scenes/lightfx (one light plane, black backdrop; viewer at 12,12,
view 15x15). One launch.

- off: Bloom and Animated lights off (cvars opendream.light_bloom / light_anim), tg look and SS14 look: each frame
  equals regress/golden/lightfx_off_<look>.png, recorded on a build before the effects with -D NOANIM
  (LIGHTFX_RECORD=1 records them again: run it on such a build).
- bloom, each look: pixels just outside the bright lamp's lit shape (40 of 255 or less in the off frame, within a tile of
  a lit pixel, round the lamp at 8,16) are brighter with bloom on; the dark room (15..18, 5..8) is unchanged (0 px).
- anim: the pulse lamp (17,16) changes between frames while the client applies no new state of any light entity
  (probe status light_states); Animated lights off: its frames are all the same and equal the golden's (the steady
  base value).
- glide: the carrier's moving light during one step east (6,8 -> 7,8; the pillar at 8,9 casts a shadow north-east):
  the dark pixel count behind the pillar takes several values over the frames of the step (a shadow that moves with
  the holder each frame; one value a tile would be a step).
- cost: CPU ms a frame (probe mapsplit: light, lightdraw, bloom) with each effect off and on, while the pulse lamp
  animates (every frame drawn). GPU ms from loopstats, unreliable while the PC is busy.
"""
import os
import time
from pathlib import Path

import numpy as np
from PIL import Image

OUT = Path(__file__).resolve().parent.parent / "out" / "lightfx"
GOLDEN = Path(__file__).resolve().parent / "golden"
EYE = (12, 12)
VIEW = 15
BRIGHT = (8, 16)
PULSE = (17, 16)
DARK_ROOM = (15, 18, 5, 8)
SHADOW_BOX = (8.6, 11.4, 9.6, 12.4)   # view tiles x0, x1, y0, y1 behind the pillar at 8,9
GLIDE_MIN_VALUES = 4
ANIM_MIN_VALUES = 5


def geometry(img):
    h, w = img.shape[:2]
    t = min(w, h) / VIEW
    return t, (w - VIEW * t) / 2, (h - VIEW * t) / 2


def px_of(img, x, y):
    """Pixel column, row of map point x, y (tile t covers t - 0.5 .. t + 0.5)"""
    t, ox, oy = geometry(img)
    return ox + (x - EYE[0] + VIEW / 2) * t, oy + (EYE[1] + VIEW / 2 - y) * t


def box(img, x0, x1, y0, y1):
    """Pixels of the map box x0..x1, y0..y1 (map units, edges of tiles at .5)"""
    c0, r1 = px_of(img, x0, y0)
    c1, r0 = px_of(img, x1, y1)
    return img[int(round(r0)):int(round(r1)), int(round(c0)):int(round(c1))]


def tiles(img, tx0, tx1, ty0, ty1):
    return box(img, tx0 - 0.5, tx1 + 0.5, ty0 - 0.5, ty1 + 0.5)


def settled(p, timeout=6.0):
    dump_dir = p.dir / "framedump"
    last, deadline = None, time.time() + timeout
    while time.time() < deadline:
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        frames = sorted(dump_dir.glob("*.png"))
        if frames:
            img = np.asarray(Image.open(frames[-1]).convert("RGB")).astype(np.int16)
            if last is not None and last.shape == img.shape and np.array_equal(last, img):
                return img
            last = img
        time.sleep(0.1)
    return last


def film(p, n, command=None):
    dump_dir = p.dir / "framedump"
    for f in dump_dir.glob("*.png"):
        f.unlink()
    p.framedump(n, n, command) if command else p.framedump(n, n)
    return [np.asarray(Image.open(f).convert("RGB")).astype(np.int16) for f in sorted(dump_dir.glob("*.png"))]


def ring_mask(off):
    """Pixels round the bright lamp outside its lit shape (max channel <= 40 in the off frame) and within 1 tile of a
    pixel over 40: just outside it. Only the lamp's own quarter away from the other lights (north and west)."""
    t, _, _ = geometry(off)
    g = off.max(axis=2)
    h, w = g.shape
    lit = g > 40
    near = np.zeros_like(lit)
    r = int(round(t))
    ys, xs = np.nonzero(lit)
    for dy in range(-r, r + 1, 2):
        for dx in range(-r, r + 1, 2):
            if dx * dx + dy * dy > r * r:
                continue
            yy, xx = np.clip(ys + dy, 0, h - 1), np.clip(xs + dx, 0, w - 1)
            near[yy, xx] = True
    mask = near & (g <= 40)
    # Only round the bright lamp: within 4.5 tiles of it, north of y 13.5 (the carrier's light is south)
    cx, cy = px_of(off, *BRIGHT)
    yy, xx = np.mgrid[0:h, 0:w]
    mask &= np.hypot(xx - cx, yy - cy) < 4.5 * t
    mask &= yy < px_of(off, 0, 13.5)[1]
    return mask


def run_lightfx(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    record = bool(os.environ.get("LIGHTFX_RECORD"))
    p = Probe("odprobe", timeout=10)
    defs = ["-D", "NOANIM"] if record else []
    odh("scene", "lightfx", 480, 480, "--od-only", "--wait", 0, *defs, "--cvar", p.cvar)
    fails, lines = [], []

    def note(line):
        lines.append(line)
        print(f"  {case}: {line}")

    def save(img, name):
        if img is not None:
            Image.fromarray(img.astype(np.uint8)).save(OUT / f"{name}.png")

    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        if not record:
            p.set_cvar("opendream.light_bloom", "false")
            p.set_cvar("opendream.light_anim", "false")
        offs = {}
        for look in ("tg", "ss14"):
            p.set_cvar("opendream.light_look", "1" if look == "ss14" else "0")
            time.sleep(0.3)
            off = offs[look] = settled(p)
            save(off, f"off_{look}")
            ref_path = GOLDEN / f"lightfx_off_{look}.png"
            if off is None:
                fails.append(f"{case}: {look}: no frame")
                continue
            if record:
                Image.fromarray(off.astype(np.uint8)).save(ref_path)
                note(f"off {look}: golden recorded {ref_path.name}")
                continue
            ref = np.asarray(Image.open(ref_path).convert("RGB")).astype(np.int16)
            diff = int((np.abs(ref - off).max(axis=2) > 0).sum()) if ref.shape == off.shape else -1
            note(f"off {look}: pixels differing from the golden {diff}")
            if diff != 0:
                fails.append(f"{case}: effects off, {look} look: {diff} px differ from the picture before them")

        # Item 1: the moving light's shadow behind the pillar during one step east (runs on an old build too)
        p.set_cvar("opendream.light_look", "0")
        p.command("put 6 8")
        settled(p)
        frames = film(p, 40, "go 4")
        counts = [int((box(f, *SHADOW_BOX).max(axis=2) < 12).sum()) for f in frames]
        values = sorted(set(counts))
        note(f"glide: {len(frames)} frames kept, shadow px behind the pillar {counts[:3]}..{counts[-3:]}, "
             f"{len(values)} values")
        for i in (0, len(frames) // 2, len(frames) - 1):
            if frames:
                save(frames[i], f"glide_{i:02d}")
        if len(values) < GLIDE_MIN_VALUES:
            fails.append(f"{case}: the moving light's shadow steps: {len(values)} values over the step")
        p.command("put 6 8")

        if record:
            return fails

        # Item 1: a static light on a walking mob (no Turf: it follows the mob) in the SS14 look moves with the glide
        p.command("lit 1")
        p.set_cvar("opendream.light_look", "1")
        p.command("put 6 7")
        settled(p)
        frames = film(p, 40, "go 4")
        xs = []
        for f in frames:
            b = box(f, 4.6, 11.5, 4.6, 8.5).max(axis=2).astype(float)
            b = np.where(b > 20, b, 0)
            if b.sum():
                xs.append(round(float((b.sum(axis=0) * np.arange(b.shape[1])).sum() / b.sum()), 1))
        jumps = [b - a for a, b in zip(xs, xs[1:])]
        note(f"static glide ss14: {len(frames)} frames kept, light centre x {len(set(xs))} values, largest step "
             f"{max(jumps, default=0):.1f} px")
        if len(set(xs)) < GLIDE_MIN_VALUES or max(jumps, default=99) > 8:
            fails.append(f"{case}: a static light on a walking mob steps a tile in the SS14 look: {xs}")
        p.command("lit 0")
        p.set_cvar("opendream.light_look", "0")
        p.command("put 6 8")

        # Item 3: bloom, each look
        for look in ("tg", "ss14"):
            off = offs.get(look)
            if off is None:
                continue
            p.set_cvar("opendream.light_look", "1" if look == "ss14" else "0")
            p.set_cvar("opendream.light_bloom", "true")
            time.sleep(0.3)
            on = settled(p)
            p.set_cvar("opendream.light_bloom", "false")
            save(on, f"bloom_{look}")
            if on is None or on.shape != off.shape:
                fails.append(f"{case}: bloom {look}: no frame")
                continue
            ring = ring_mask(off)
            gain = on.max(axis=2)[ring].astype(float) - off.max(axis=2)[ring]
            room = int((np.abs(tiles(on, *DARK_ROOM) - tiles(off, *DARK_ROOM)).max(axis=2) > 0).sum())
            note(f"bloom {look}: ring {int(ring.sum())} px, mean gain {gain.mean():.1f}, brighter {int((gain > 0).sum())}; "
                 f"dark room changed {room} px")
            if ring.sum() < 50 or gain.mean() < 0.5 or (gain > 0).mean() < 0.4:
                fails.append(f"{case}: bloom {look}: just outside the bright lamp not brighter (mean gain {gain.mean():.1f})")
            if room != 0:
                fails.append(f"{case}: bloom {look}: the dark room changed {room} px")
            diff = np.clip(np.abs(on - off).max(axis=2) * 8, 0, 255).astype(np.uint8)
            Image.fromarray(diff).save(OUT / f"bloom_{look}_diff.png")

        # Item 4: the pulse lamp animates on the client
        p.set_cvar("opendream.light_look", "0")
        ref = np.asarray(Image.open(GOLDEN / "lightfx_off_tg.png").convert("RGB")).astype(np.int16)
        for look in ("tg", "ss14"):
            p.set_cvar("opendream.light_look", "1" if look == "ss14" else "0")
            p.set_cvar("opendream.light_anim", "true")
            time.sleep(0.2)
            s0 = p.send("status")
            frames = film(p, 30)
            s1 = p.send("status")
            means = [round(float(tiles(f, PULSE[0] - 1, PULSE[0] + 1, PULSE[1] - 1, PULSE[1] + 1).mean()), 1) for f in frames]
            states = (s1.get("light_states") or 0) - (s0.get("light_states") or 0)
            note(f"anim {look}: {len(frames)} frames kept, pulse lamp mean {min(means, default=0)}..{max(means, default=0)}, "
                 f"{len(set(means))} values; light states applied meanwhile {states}")
            if len(set(means)) < ANIM_MIN_VALUES:
                fails.append(f"{case}: anim {look}: the pulse lamp does not change from frame to frame ({len(set(means))} values)")
            if states != 0:
                fails.append(f"{case}: anim {look}: {states} light states came while it animated")
        p.set_cvar("opendream.light_look", "0")
        p.set_cvar("opendream.light_anim", "false")
        time.sleep(0.2)
        frames = film(p, 10)
        steady = [tiles(f, PULSE[0] - 2, PULSE[0] + 2, PULSE[1] - 2, PULSE[1] + 2) for f in frames]
        golden_part = tiles(ref, PULSE[0] - 2, PULSE[0] + 2, PULSE[1] - 2, PULSE[1] + 2)
        moving = sum(1 for a, b in zip(steady, steady[1:]) if not np.array_equal(a, b))
        base = int((np.abs(steady[-1] - golden_part).max(axis=2) > 0).sum()) if steady else -1
        note(f"anim off: {len(frames)} frames kept, {moving} changes between them, {base} px off the base value")
        if moving or base != 0:
            fails.append(f"{case}: Animated lights off: the lamp is not steady at its base value ({moving} changes, {base} px)")

        # Cost: CPU ms a frame by part while the pulse lamp animates (every frame drawn)
        cost = {}
        p.set_cvar("opendream.perf_display", "2")  # GPU frame timing on
        for name, bloom, anim in (("base", False, True), ("bloom", True, True), ("still", False, False)):
            p.set_cvar("opendream.light_bloom", "true" if bloom else "false")
            p.set_cvar("opendream.light_anim", "true" if anim else "false")
            if not anim:
                p.command("go 4")
            time.sleep(0.3)
            s0 = p.send("mapsplit", "on")
            l0 = p.send("loopstats")
            time.sleep(1.5)
            s = p.send("mapsplit", "get")
            l1 = p.send("loopstats")
            p.send("mapsplit", "off")
            n = max(1, s.get("frames_rendered", 0) - s0.get("frames_rendered", 0))
            ms = s.get("ms", {})
            gpu_frames = (l1.get("gpu_frames") or 0) - (l0.get("gpu_frames") or 0)
            gpu = ((l1.get("gpu_ms") or 0) - (l0.get("gpu_ms") or 0)) / max(1, gpu_frames)
            cost[name] = {k: ms.get(k, 0) / n for k in ("light", "lightdraw", "bloom")}
            inner = {"lightdraw", "bloom", "lightscan", "lightfield", "lightpixel"}
            total = sum(v for k, v in ms.items() if k not in inner) / n
            note(f"cost {name}: frames {n}, map {total:.3f} ms, light {cost[name]['light']:.3f} ms, lightdraw "
                 f"{cost[name]['lightdraw']:.3f} ms, bloom {cost[name]['bloom']:.3f} ms a frame; GPU {gpu:.2f} ms a frame "
                 f"({gpu_frames} timed)")
            if not anim:
                p.command("go 8")
        p.set_cvar("opendream.perf_display", "0")
        p.set_cvar("opendream.light_bloom", "false")
        p.set_cvar("opendream.light_anim", "false")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails
