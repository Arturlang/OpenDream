"""Client case lightfx: engine light effects of wave 1, scenes/lightfx (one light plane, black backdrop; viewer at 12,12,
view 15x15). One launch.

- off: Bloom and Animated lights off (cvars opendream.light_bloom / light_anim), tg look and SS14 look: each frame
  equals regress/golden/lightfx_off_<look>.png, recorded on a build before the effects with -D NOANIM
  (LIGHTFX_RECORD=1 records them again: run it on such a build).
- bloom (a glow at each source the viewer sees, MISC-61), each look: the bright lamp's own spot (0.4 tile) is brighter
  by 20 of 255 or more; its lit floor 1.3..2.5 tiles out gains 1 or less on average; with a lamp on in the dark room
  (15..18, 5..8; the viewer does not see it) the room is unchanged (0 px).
- fill and feather (MISC-61 items 3 and 4), each look: see fill_check. The harness starts scene clients with both off
  (client.py SCENE_CVARS), so the other light cases keep their exact pictures.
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



FILL, FEATHER = 0.7, 0.5  # the defaults of opendream.light_shadow_fill and light_feather
FILL_MIN_GAIN = 5       # mean gain (of 255) in the shadow cone that another lamp lights, fill on


def light_frame(p, look, fill, feather):
    p.set_cvar("opendream.light_look", "1" if look == "ss14" else "0")
    p.set_cvar("opendream.light_shadow_fill", str(fill))
    p.set_cvar("opendream.light_feather", str(feather))
    time.sleep(0.3)
    return settled(p)


def steep(img, region):
    """The 99.8th percentile of the step between neighbour pixels (max channel), both axes, in a map box; pixels by
    the floor's tile lines are left out (their steps are the icon's, not the light's)"""
    t, ox, oy = geometry(img)
    h, w = img.shape[:2]
    yy, xx = np.mgrid[0:h, 0:w]
    near = lambda v, o: np.abs(((v - o) % t + t / 2) % t - t / 2) < 3  # noqa: E731
    g = img.max(axis=2).astype(float)
    g[near(xx, ox) | near(yy, oy)] = np.nan
    g = box(g[..., None], *region)[..., 0]
    steps = np.concatenate([np.abs(np.diff(g, axis=0)).ravel(), np.abs(np.diff(g, axis=1)).ravel()])
    steps = steps[~np.isnan(steps)]
    return float(np.percentile(steps, 99.8)) if steps.size else 0.0


def fill_check(p, case, note, save, fails):
    """The moving light at 6,8 casts a shadow behind the pillar at 8,9; a lamp at 12,11 lights that cone from the
    east. Fill on: the cone (dark without the lamp, lit by it) gains FILL_MIN_GAIN or more; without the lamp the
    cone stays as dark (gain under 1); the dark room is unchanged."""
    for look in ("tg", "ss14"):
        p.command("filllamp 0")
        alone = light_frame(p, look, 0, 0)
        alone_fill = light_frame(p, look, FILL, 0)
        p.command("filllamp 1")
        base = light_frame(p, look, 0, 0)
        filled = light_frame(p, look, FILL, 0)
        # The menu entries Shadow fill and Feathering off: the strengths stay, the picture is the plain one
        p.set_cvar("opendream.light_shadow_fill_on", "false")
        p.set_cvar("opendream.light_feather_on", "false")
        toggled = light_frame(p, look, FILL, FEATHER)
        p.set_cvar("opendream.light_shadow_fill_on", "true")
        p.set_cvar("opendream.light_feather_on", "true")
        if toggled is None or base is None or not np.array_equal(toggled, base):
            fails.append(f"{case}: fill {look}: with the Shadow fill and Feathering entries off the picture is not the plain one")
        light_frame(p, "tg", 0, 0)
        p.command("filllamp 0")
        if any(f is None for f in (alone, alone_fill, base, filled)):
            fails.append(f"{case}: fill {look}: no frame")
            continue
        for img, name in ((base, "base"), (filled, "fill"), (alone, "alone"), (alone_fill, "alone_fill")):
            save(img, f"fill_{look}_{name}")
        a = box(alone, *SHADOW_BOX).max(axis=2)
        b = box(base, *SHADOW_BOX).max(axis=2)
        cone = (a < 12) & (b > 12)
        gain = float((box(filled, *SHADOW_BOX).max(axis=2)[cone] - b[cone]).mean()) if cone.any() else -1
        dark = a < 12
        dark_gain = float((box(alone_fill, *SHADOW_BOX).max(axis=2)[dark] - a[dark]).mean()) if dark.any() else -1
        room = int((np.abs(tiles(filled, *DARK_ROOM) - tiles(base, *DARK_ROOM)).max(axis=2) > 0).sum())
        note(f"fill {look}: cone {int(cone.sum())} px gains {gain:.1f}; cone with no other light gains {dark_gain:.2f}; "
             f"dark room changed {room} px")
        if not cone.any() or gain < FILL_MIN_GAIN:
            fails.append(f"{case}: fill {look}: the shadow cone in the other lamp's light is not filled (gain {gain:.1f})")
        if dark_gain > 1 or dark_gain < 0:
            fails.append(f"{case}: fill {look}: a shadow no other light reaches got lighter ({dark_gain:.2f})")
        if room:
            fails.append(f"{case}: fill {look}: the dark room changed {room} px")


SOFT_FREE = (5, 11, 15, 19)         # tiles round the bright lamp with no wall in its reach
SOFT_EDGE = (6.5, 12.5, 7.5, 13.4)  # map box round the pillar's shadow
SOFT_MIN_CUT = 0.35                 # share the steepest step at the shadow edge must lose with feathering on


def soft_check(p, case, note, save, fails):
    """Feathering softens only the edges of cast shadows. (a) Where no wall is in reach of the light, feather 1 and
    feather 0 give the same picture. (b) The shadow of the pillar at 8,9 (the carrier's moving light, put 6 8; in the
    Cast shadows look also the carrier's static light, lit 1): with feather 0 its edge is a hard step, with feather 1
    the steepest step drops by SOFT_MIN_CUT or more. (c) A lamp at 13,8 west of the wall x 14: the dark room on the
    other side stays as dark (0 px) with feather 1."""
    rows = [("tg", "moving"), ("ss14", "moving"), ("ss14", "static")]
    for look, kind in rows:
        if kind == "static":
            p.command("lit 1")
        p.command("put 6 8")
        hard = light_frame(p, look, 0, 0)
        soft = light_frame(p, look, 0, 1.0)
        p.command("walllamp 1")
        wall_hard = light_frame(p, look, 0, 0)
        wall_soft = light_frame(p, look, 0, 1.0)
        p.command("walllamp 0")
        if kind == "static":
            p.command("lit 0")
        light_frame(p, "tg", 0, 0)
        if any(f is None for f in (hard, soft, wall_hard, wall_soft)):
            fails.append(f"{case}: soft {look} {kind}: no frame")
            continue
        for img, name in ((hard, "hard"), (soft, "soft"), (wall_hard, "wall_hard"), (wall_soft, "wall_soft")):
            save(img, f"soft_{look}_{kind}_{name}")
        free = np.abs(tiles(soft, *SOFT_FREE) - tiles(hard, *SOFT_FREE)).max(axis=2)
        changed = int((free > 2).sum())
        s0, s1 = steep(hard, SOFT_EDGE), steep(soft, SOFT_EDGE)
        room = int((np.abs(tiles(wall_soft, *DARK_ROOM) - tiles(wall_hard, *DARK_ROOM)).max(axis=2) > 0).sum())
        note(f"soft {look} {kind}: no-wall area {changed} px changed (max {int(free.max())}); steepest shadow step "
             f"{s0:.0f} -> {s1:.0f}; dark room behind the wall changed {room} px")
        if changed:
            fails.append(f"{case}: soft {look} {kind}: feathering changed {changed} px where no wall is in reach")
        if s1 > s0 * (1 - SOFT_MIN_CUT):
            fails.append(f"{case}: soft {look} {kind}: the shadow edge is not softer ({s0:.0f} -> {s1:.0f})")
        if room:
            fails.append(f"{case}: soft {look} {kind}: light through the wall: the dark room changed {room} px")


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

        # Shadow fill and feathering (cvars opendream.light_shadow_fill / light_feather)
        fill_check(p, case, note, save, fails)
        soft_check(p, case, note, save, fails)

        # Item 3 (MISC-61 item 2): bloom is a glow at the sources the viewer sees, not a lift of the lit room. A lamp
        # in the dark room (hidden from the viewer) is on for both frames.
        p.command("hidlamp 1")
        for look in ("tg", "ss14"):
            p.set_cvar("opendream.light_look", "1" if look == "ss14" else "0")
            p.set_cvar("opendream.light_bloom", "false")
            time.sleep(0.3)
            off = settled(p)
            p.set_cvar("opendream.light_bloom", "true")
            time.sleep(0.3)
            on = settled(p)
            p.set_cvar("opendream.light_bloom", "false")
            save(off, f"bloom_off_{look}")
            save(on, f"bloom_{look}")
            if on is None or off is None or on.shape != off.shape:
                fails.append(f"{case}: bloom {look}: no frame")
                continue
            gain = on.max(axis=2).astype(float) - off.max(axis=2)
            t, _, _ = geometry(off)
            h, w = gain.shape
            yy, xx = np.mgrid[0:h, 0:w]
            cx, cy = px_of(off, *BRIGHT)
            dist = np.hypot(xx - cx, yy - cy) / t
            core = gain[dist < 0.4].mean()
            # Lit floor round the bright lamp past the glow (1.3 .. 2.5 tiles), north of the carrier's light
            lit = (dist > 1.3) & (dist < 2.5) & (yy < px_of(off, 0, 13.5)[1]) & (off.max(axis=2) > 40)
            far = gain[lit].mean() if lit.any() else -1
            room = int((np.abs(tiles(on, *DARK_ROOM) - tiles(off, *DARK_ROOM)).max(axis=2) > 0).sum())
            note(f"bloom {look}: gain at the lamp {core:.1f}, on lit floor 1.3-2.5 tiles out {far:.2f} ({int(lit.sum())} px); "
                 f"dark room (hidden lamp) changed {room} px")
            if core < 20:
                fails.append(f"{case}: bloom {look}: no glow at the bright lamp (gain {core:.1f})")
            if far > 1.0 or far < 0:
                fails.append(f"{case}: bloom {look}: the lit room got brighter away from the lamp (gain {far:.2f})")
            if room != 0:
                fails.append(f"{case}: bloom {look}: glow through walls: the dark room changed {room} px")
            diff = np.clip(np.abs(on - off).max(axis=2) * 4, 0, 255).astype(np.uint8)
            Image.fromarray(diff).save(OUT / f"bloom_{look}_diff.png")
        p.command("hidlamp 0")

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
