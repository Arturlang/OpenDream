"""Client case of engine lighting (PERF-11, option B), the proof scene scenes/enginelight.

enginelight: the scene twice, /tg/'s lighting plane filled by lighting objects (tg's corner maths in DM) and by the
    engine (-D ENGINE: od_set_light, od_light_plane). The same frame of each step must match by pixels: max channel
    difference and pixels off by more than 2 (of 255). Steps: plain; nv (night vision cutoff 10, colours 10,25,10);
    lampoff (the white lamp's light removed: a run-time change); lampon. Engine run: the probe's light_builds grows at
    lampoff (the field is built again) and light_sources is 4 then 5. The base lit corner has no lighting objects (as a
    tg area without static lighting): the engine run marks the other turfs with od_light_tile (ENGINELIGHT_DEFINES=NOMASK
    leaves that out: the blue light spills into the corner, max 18, 1722 px over 2).
Numbers: out/enginelight/metrics.txt; frames out/enginelight/<mode>_<step>.png, diff_<step>.png.
"""
import json
import math
import os
import re
import time
from pathlib import Path

import numpy as np
from PIL import Image

from still import still

OUT = Path(__file__).resolve().parent.parent / "out" / "enginelight"
STEPS = (("plain", None), ("nv", "nv"), ("lampoff", "lampoff"), ("lampon", "lampon"))
MAX_DIFF = 3      # of 255, any channel
MAX_OFF_SHARE = 0.002  # pixels off by more than 2


def verify_start(p):
    """SPRITECACHE_VERIFY=1: kept sprite lists are checked against lists made again (probe spritecache verify)"""
    if os.environ.get("SPRITECACHE_VERIFY"):
        p.send("spritecache", "verify", "on")


def verify_end(p, case, fails, lines):
    if not os.environ.get("SPRITECACHE_VERIFY"):
        return
    v = p.send("spritecache", "verify", "get")
    p.send("spritecache", "verify", "off")
    line = f"sprite cache verify: compared {v.get('compared')}, mismatches {v.get('mismatches')}"
    lines.append(line)
    print(f"  {case}: {line}")
    if v.get("mismatches"):
        fails.append(f"{case}: {line}; last {v.get('last')}")


def settled(p, timeout=6.0):
    """A picture that no longer changes (the change has arrived and is drawn)"""
    return still(p, 0.15, timeout)


def run_mode(case, odh, Probe, ProbeError, engine, fails, extra=(), steps=STEPS):
    p = Probe("odprobe", timeout=10)
    # engine: True (engine sources only), False (lighting objects only), "both" (both, as /tg/ on OD)
    defines = (["-D", "ENGINE"] if engine is True else ["-D", "BOTH"] if engine == "both" else []) + list(extra)
    # ENGINELIGHT_DEFINES=NOMASK (comma list): extra defines of the engine run, to see a part fail by hand
    for d in (os.environ.get("ENGINELIGHT_DEFINES", "").split(",") if engine is True else []):
        if d:
            defines += ["-D", d]
    odh("scene", "enginelight", 520, 540, "--od-only", "--wait", 0, *defines, "--cvar", p.cvar)
    shots, status = {}, []
    try:
        p.wait_ready()
        # The player's menu choice OpenDream > Engine lighting (off by default)
        p.set_cvar("opendream.engine_lighting", "true" if engine is True else "false")
        if engine == "both":
            # Off: the lighting objects; on: the engine's light in their place, at once
            shots["off"] = settled(p)
            p.set_cvar("opendream.engine_lighting", "true")
            time.sleep(0.3)
            shots["on"] = settled(p)
            p.set_cvar("opendream.engine_lighting", "false")
            time.sleep(0.3)
            shots["off_again"] = settled(p)
            # The server forces it (od_light_force): drawn though the player's choice is off; the menu entry fixed on
            p.command("force 1")
            time.sleep(0.6)
            shots["forced"] = settled(p)
            # The scene's skin has no menu bar: the OpenDream entries are in the title bar menu
            bar = json.dumps(p.send("sysmenu"), ensure_ascii=False)
            shots["forced_menu"] = bar
            p.command("force 0")
            time.sleep(0.6)
            shots["unforced"] = settled(p)
            return shots, status
        for name, verb in steps:
            builds = p.send("status").get("light_builds", 0)
            if verb:
                p.command(verb)
                time.sleep(0.4)
            shots[name] = settled(p)
            st = p.send("status")
            status.append((name, builds, st.get("light_builds"), st.get("light_sources"), st.get("light_build_ms"),
                           st.get("light_check_ms")))
    except ProbeError as e:
        fails.append(f"{case}: {'engine' if engine else 'dm'}: probe: {e}")
    return shots, status


def run_enginelight(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    fails, lines = [], []
    dm, _ = run_mode(case, odh, Probe, ProbeError, False, fails)
    eng, status = run_mode(case, odh, Probe, ProbeError, True, fails)
    for name, _ in STEPS:
        a, b = dm.get(name), eng.get(name)
        if a is None or b is None or a.shape != b.shape:
            fails.append(f"{case}: {name}: no frame to compare")
            continue
        Image.fromarray(a.astype(np.uint8)).save(OUT / f"dm_{name}.png")
        Image.fromarray(b.astype(np.uint8)).save(OUT / f"engine_{name}.png")
        d = np.abs(a - b).max(axis=2)
        Image.fromarray(np.clip(d * 16, 0, 255).astype(np.uint8)).save(OUT / f"diff_{name}.png")
        worst, off = int(d.max()), float((d > 2).mean())
        line = f"{name}: max {worst}, mean {d.mean():.3f}, over 2: {off * 100:.3f}% ({int((d > 2).sum())} px)"
        lines.append(line)
        print(f"  {case}: {line}")
        if worst > MAX_DIFF or off > MAX_OFF_SHARE:
            fails.append(f"{case}: {name}: engine light differs from lighting objects: {line}")
        if name != "plain" and np.array_equal(dm.get("plain"), a):
            fails.append(f"{case}: {name}: the step changed nothing (scene)")
    for name, before, after, sources, build_ms, check_ms in status:
        line = f"engine {name}: builds {before} -> {after}, sources {sources}, build {build_ms} ms, check {check_ms} ms"
        lines.append(line)
        print(f"  {case}: {line}")
    by = {s[0]: s for s in status}
    if "lampoff" in by and not (by["lampoff"][2] or 0) > (by["lampoff"][1] or 0):
        fails.append(f"{case}: lampoff built no new light field")
    if "plain" in by and by["plain"][3] != 5:
        fails.append(f"{case}: plain: {by['plain'][3]} sources, the scene has 5")
    if "lampoff" in by and by["lampoff"][3] != 4:
        fails.append(f"{case}: lampoff: {by['lampoff'][3]} sources, want 4")

    # Both lightings in one world (as /tg/ on OD): the player's toggle picks one, at once
    both, _ = run_mode(case, odh, Probe, ProbeError, "both", fails)
    menu = both.get("forced_menu") or ""
    fixed = "(off) Engine lighting" in menu and "Engine lighting ☑" in menu
    line = "forced menu: " + ("Engine lighting checked and disabled" if fixed else "entry not so: " + menu[:600])
    lines.append(line)
    print(f"  {case}: {line}")
    if not fixed:
        fails.append(f"{case}: {line}")
    for name, want, ref in (("off", "lighting objects", dm.get("plain")), ("on", "engine", eng.get("plain")),
                            ("off_again", "lighting objects", dm.get("plain")), ("forced", "engine", eng.get("plain")),
                            ("unforced", "lighting objects", dm.get("plain"))):
        got = both.get(name)
        if got is None or ref is None or got.shape != ref.shape:
            fails.append(f"{case}: both {name}: no frame")
            continue
        d = np.abs(got - ref).max(axis=2)
        line = f"both, toggle {name}: against {want} max {int(d.max())}, over 2: {(d > 2).mean() * 100:.3f}%"
        lines.append(line)
        print(f"  {case}: {line}")
        if d.max() > MAX_DIFF or (d > 2).mean() > MAX_OFF_SHARE:
            fails.append(f"{case}: {line}")

    # Multi-z (-D ZLEVEL): a lamp on level 2 by three open turfs lights level 1 under them (tg's multiz light)
    plain_only = (("plain", None),)
    dmz, _ = run_mode(case, odh, Probe, ProbeError, False, fails, ("-D", "ZLEVEL"), plain_only)
    engz, _ = run_mode(case, odh, Probe, ProbeError, True, fails, ("-D", "ZLEVEL"), plain_only)
    a, b, flat = dmz.get("plain"), engz.get("plain"), dm.get("plain")
    if a is None or b is None or flat is None or a.shape != b.shape or a.shape != flat.shape:
        fails.append(f"{case}: zlevel: no frame to compare")
    else:
        Image.fromarray(a.astype(np.uint8)).save(OUT / "dm_zlevel.png")
        Image.fromarray(b.astype(np.uint8)).save(OUT / "engine_zlevel.png")
        d = np.abs(a - b).max(axis=2)
        from_above = int((np.abs(a - flat).max(axis=2) > 2).sum())
        line = (f"zlevel: max {int(d.max())}, over 2: {(d > 2).mean() * 100:.3f}% ({int((d > 2).sum())} px); "
                f"lighting objects lit from level 2: {from_above} px")
        lines.append(line)
        print(f"  {case}: {line}")
        if d.max() > MAX_DIFF or (d > 2).mean() > MAX_OFF_SHARE:
            fails.append(f"{case}: engine light across levels differs from lighting objects: {line}")
        if from_above < 500:
            fails.append(f"{case}: zlevel: the scene's level 2 lamp lights nothing below: {line}")
    (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


SHIP_OUT = Path(__file__).resolve().parent.parent / "out" / "lightship"
SHIP_ANGLES = (0, 90, 180, 33)
LIT_MIN = 25  # a lamp 3 tiles away lights the floor by this much more than no lamp (of 255)
DARK_MAX = 6  # behind a wall: at most this much over no lamp


def run_lightship(case, golden, odh, Probe, ProbeError):
    """PERF-11 step 6 (SHUTTLE-15's light part), scenes/lightship: engine light across a flying ship's hull at 0, 90,
    180, 33 degrees. The screen centre is the eye's tile (a 9x9 px box); the view is 11 tiles.
    on board, eye just inside the hull hole: a host lamp 2 tiles out from the hole lights it (vs no lamp);
    on board: a host lamp 2 tiles out from a hull wall leaves the tile behind the wall (2 tiles south of the eye in the
    ship's frame) dark; on the host 1 tile out from the hole: a lamp on board 2 tiles in lights it.
    Before (client fields of the eye's grid only, sources of the eye's grid only): neither crosses the hull."""
    SHIP_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, lines = [], []

    def level(dy_tiles=0):
        img = settled(p)
        if img is None:
            return None, None
        h, w = img.shape[:2]
        tile = min(w, h) / 11
        cx, cy = w / 2, h / 2 + dy_tiles * tile
        box = img[int(cy) - 4:int(cy) + 5, int(cx) - 4:int(cx) + 5]
        return float(box.mean()), img

    try:
        p.wait_ready()
        verify_start(p)
        # LIGHTSHIP_BEFORE=1: the eye grid's light only (as before step 6), to see the case fail by hand. Set either
        # way: the client is reused between cases.
        p.set_cvar("opendream.engine_light_grids", "false" if os.environ.get("LIGHTSHIP_BEFORE") else "true")
        p.set_cvar("opendream.engine_lighting", "true")
        for angle in SHIP_ANGLES:
            p.command(f"pose {angle}")
            p.command("eye 1")
            p.command("lamps 0 0 0")
            dark, _ = level()
            dark_south, _ = level(2)
            p.command("lamps 1 0 0")
            lit, img = level()
            if img is not None:
                Image.fromarray(img.astype(np.uint8)).save(SHIP_OUT / f"a{angle}_board_out.png")
            p.command("lamps 0 1 0")
            behind, img = level(2)
            if img is not None:
                Image.fromarray(img.astype(np.uint8)).save(SHIP_OUT / f"a{angle}_board_wall.png")
            p.command("eye 0")
            p.command("lamps 0 0 0")
            host_dark, _ = level()
            p.command("lamps 0 0 1")
            host_lit, img = level()
            if img is not None:
                Image.fromarray(img.astype(np.uint8)).save(SHIP_OUT / f"a{angle}_host_in.png")
            if None in (dark, dark_south, lit, behind, host_dark, host_lit):
                fails.append(f"{case}: {angle}: no frame")
                continue
            line = (f"{angle} deg: on board, host lamp through the hole {lit:.1f} (none {dark:.1f}); behind the wall "
                    f"{behind:.1f} (none {dark_south:.1f}); on the host, ship lamp {host_lit:.1f} (none {host_dark:.1f})")
            lines.append(line)
            print(f"  {case}: {line}")
            if lit - dark < LIT_MIN:
                fails.append(f"{case}: {angle}: a host lamp does not light the ship through the hole: {line}")
            if behind - dark_south > DARK_MAX:
                fails.append(f"{case}: {angle}: a host lamp lights through the hull wall: {line}")
            if host_lit - host_dark < LIT_MIN:
                fails.append(f"{case}: {angle}: a ship lamp does not light the host through the hole: {line}")
            # A moving light carried on board at 22,20: out through the hole onto the host; the hull wall stops it
            if not os.environ.get("LIGHTSHIP_BEFORE"):
                p.command("lamps 0 0 0")
                p.command("dyn 0")
                p.command("eye 0")
                hole_dark, _ = level()
                p.command("dyn 1")
                hole_lit, img = level()
                if img is not None:
                    Image.fromarray(img.astype(np.uint8)).save(SHIP_OUT / f"a{angle}_host_dyn_hole.png")
                p.command("eye 2")
                wall_lit, img = level()
                if img is not None:
                    Image.fromarray(img.astype(np.uint8)).save(SHIP_OUT / f"a{angle}_host_dyn_wall.png")
                p.command("dyn 0")
                wall_dark, _ = level()
                if None in (hole_dark, hole_lit, wall_lit, wall_dark):
                    fails.append(f"{case}: {angle}: moving light: no frame")
                else:
                    line = (f"{angle} deg: moving light on board: on the host by the hole {hole_lit:.1f} (off "
                            f"{hole_dark:.1f}); behind the hull wall {wall_lit:.1f} (off {wall_dark:.1f})")
                    lines.append(line)
                    print(f"  {case}: {line}")
                    if hole_lit - hole_dark < LIT_MIN:
                        fails.append(f"{case}: {angle}: a moving light on board does not light the host through the hole: {line}")
                    if wall_lit - wall_dark > DARK_MAX:
                        fails.append(f"{case}: {angle}: a moving light on board lights through the hull wall: {line}")
        # The lit ship drifts, then turns, eye on the host then on board: only the tiles it was and is over are
        # sampled again (part scans), and they equal a full scan's (opendream.engine_light_verify_scan)
        if not os.environ.get("LIGHTSHIP_BEFORE"):
            # Kept seen turfs of other grids' sources against fresh ones (opendream.engine_light_verify_cache),
            # per-pixel sources and the corner field (pixel sources off)
            p.set_cvar("opendream.engine_light_verify_scan", "true")
            p.set_cvar("opendream.engine_light_verify_cache", "true")
            p.command("pose 0")
            p.command("lamps 1 1 1")
            s0 = p.send("status")
            for eye, pixel in ((0, "true"), (1, "true"), (0, "false")):
                p.set_cvar("opendream.engine_light_pixel_sources", pixel)
                p.command(f"eye {eye}")
                p.command("drift 0.5 0 0")
                time.sleep(1.5)
                p.command("drift 0 0 15")
                time.sleep(1.5)
                p.command("drift 0 0 0")
            s1 = p.send("status")
            p.set_cvar("opendream.engine_light_verify_scan", "false")
            p.set_cvar("opendream.engine_light_verify_cache", "false")
            p.set_cvar("opendream.engine_light_pixel_sources", "true")
            checks = (s1.get("light_seen_checks") or 0) - (s0.get("light_seen_checks") or 0)
            seen_diffs = (s1.get("light_seen_diffs") or 0) - (s0.get("light_seen_diffs") or 0)
            built = (s1.get("light_seen_builds") or 0) - (s0.get("light_seen_builds") or 0)
            line = f"drift and turn: kept seen turfs checked {checks}, built {built}, differ {seen_diffs}"
            lines.append(line)
            print(f"  {case}: {line}")
            if checks < 50 or seen_diffs != 0:
                fails.append(f"{case}: kept seen turfs: {line}")
            # A part scan reads other grids' tiles from their layers' scans, not from the map each tile (cost)
            parts = (s1.get("light_part_scans") or 0) - (s0.get("light_part_scans") or 0)
            lookups = (s1.get("light_other_lookups") or 0) - (s0.get("light_other_lookups") or 0)
            samples = (s1.get("light_other_samples") or 0) - (s0.get("light_other_samples") or 0)
            share = lookups / max(1, samples)
            line = (f"drift and turn: other grids' tiles looked up on the map {lookups} of {samples} sampled in {parts} "
                    f"part scans ({share:.1%})")
            lines.append(line)
            print(f"  {case}: {line}")
            # Light textures are kept while a ship moves, not made again as their content changes size
            made = (s1.get("light_textures_made") or 0) - (s0.get("light_textures_made") or 0)
            line = f"drift and turn: light textures made {made}, atlas blocks sent alone {(s1.get('light_atlas_blocks') or 0) - (s0.get('light_atlas_blocks') or 0)}"
            lines.append(line)
            print(f"  {case}: {line}")
            if made > 12 or s1.get("light_textures_made") is None:
                fails.append(f"{case}: light textures made again while the ship moves: {line}")
            if share > 0.25 or samples < 1000 or s1.get("light_other_lookups") is None:
                fails.append(f"{case}: part scans look up other grids' tiles on the map: {line}")
            parts = (s1.get("light_part_scans") or 0) - (s0.get("light_part_scans") or 0)
            diffs = (s1.get("light_scan_diffs") or 0) - (s0.get("light_scan_diffs") or 0)
            fulls = (s1.get("light_scans") or 0) - (s0.get("light_scans") or 0) - parts
            line = f"drift and turn: part scans {parts}, full scans {fulls}, tiles a part scan got wrong {diffs}"
            lines.append(line)
            print(f"  {case}: {line}")
            if parts < 20 or diffs != 0 or s1.get("light_part_scans") is None:
                fails.append(f"{case}: moving ship scans: {line}")
        verify_end(p, case, fails, lines)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (SHIP_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


SEAM_OUT = Path(__file__).resolve().parent.parent / "out" / "lightseam"
SEAM_STEPS = 8          # nudges of 1/8 tile (or 1.5 degrees) in a row
SEAM_DIFF = 24          # a pixel changed by more than this (of 255) between two nudges
SEAM_RATIO = 2.0        # the most changed pixels of a nudge, against the median of the row (plus SEAM_SLACK)
SEAM_SLACK = 100


def seam_row(p, settle, nudge, n=SEAM_STEPS):
    """Frames before and after each of n equal nudges; pixels changed by each nudge"""
    first = settle()
    for _ in range(8):
        # After an eye or pose change a frame or two can be black (not drawn yet)
        if first is not None and first.mean() > 1:
            break
        time.sleep(0.3)
        first = settle()
    frames = [first]
    for _ in range(n):
        p.command(nudge)
        frames.append(settle())
    counts = []
    for a, b in zip(frames, frames[1:]):
        if a is None or b is None or a.shape != b.shape:
            return frames, None
        counts.append(int((np.abs(a - b).max(axis=2) > SEAM_DIFF).sum()))
    return frames, counts


def film_kind(motion):
    """move, turn or board, from a film's scene command"""
    if motion == "board":
        return motion
    return "turn" if motion.endswith(" 0 0 20") else "move"


def seam_film(p, command, n=60):
    """The next n drawn frames (equal frames are left out) from the moment the command runs; whether the camera eased"""
    dump = p.dir / "framedump"
    for f in dump.glob("*.png"):
        f.unlink()
    easing = False
    if command == "eye 1":
        # Boarding: the frames of the ease that follows the jump
        p.command(command)
        end = time.time() + 1.0
        while not easing and time.time() < end:
            easing = bool(p.send("status").get("camera_easing"))
        p.framedump(n, n)
    else:
        p.framedump(n, n, command)
    files = sorted(dump.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    frames = [np.asarray(Image.open(f).convert("RGB")).astype(np.int16) for f in files]
    times = [float(f.stem.split("_")[1]) for f in files]
    return frames, times, easing


def per_time(counts, times):
    """Changed pixels of each frame pair scaled to the median time between frames: two ticks of motion between two kept
    frames change twice as much and are not a jump"""
    dts = [max(b - a, 1.0) for a, b in zip(times, times[1:])]
    ref = float(np.median(dts))
    return [int(c * ref / dt) for c, dt in zip(counts, dts)]


EASE_CHANGED = 300   # a frame pair in the ease changes more pixels than this (the light turned)
EASE_RISE = 1.25     # after its peak an ease's change per frame only falls: a later pair may be at most this x the one before
EASE_LAST = 0.6      # the last turning pair of an ease (it slows to a stop) against the ease's peak
EASE_TURNED = 14000  # pixels the light picture changes between the film's first and last frame (lightship, 33 degrees)


def board_ease_faults(counts, turned=None):
    """The film of the eye boarding a turned ship, the frames the light alone: the camera eases round over 0.3 s and the
    light must turn with it, so the light changes in each frame of the ease, most in the middle (smoothstep), little at
    the end. How many frames of the ease the film caught varies (it starts once the probe sees the ease), so the rule
    looks at the shape, not at max against median. Pair 0 can hold the eye's jump and is left out. Faults: no turning
    pair after it (the light turned all at once); a rise after the peak (a jump in the ease); the last turning pair
    near the peak or the peak itself (the light caught up at the end)."""
    ease = counts[1:]
    if turned is not None and turned < EASE_TURNED:
        return [f"the light hardly turned over the film ({turned} px between its first and last frame, want "
                f"{EASE_TURNED} or more): it does not turn with the camera"]
    turning = [i for i, c in enumerate(ease) if c > EASE_CHANGED]
    if not turning:
        return [f"the light does not turn in the ease (no pair over {EASE_CHANGED} px after the first)"]
    faults = []
    peak = max(range(len(ease)), key=lambda i: ease[i])
    for i in range(peak + 1, len(ease)):
        if ease[i] > EASE_RISE * ease[i - 1] + SEAM_SLACK:
            faults.append(f"a jump in the ease (pair {i + 1} after the peak)")
    last = turning[-1]
    if len(turning) > 1 and last == peak:
        faults.append(f"the light changes most at the end of the ease ({ease[last]})")
    elif len(turning) > 1 and ease[last] > EASE_LAST * ease[peak]:
        faults.append(f"the ease's last turning pair {ease[last]} is near its peak {ease[peak]}")
    return faults


def run_lightseam(case, golden, odh, Probe, ProbeError):
    """PERF-11 A (ships seamless), scenes/lightship, all 3 lamps on (host lamps by the hole and by the hull wall, a lamp
    on board): the ship jumps 1/8 tile at a time away from the hole (and turns 1.5 degrees at a time), eye on the host
    and on board, at 0, 90, 180, 33 degrees. Light that follows the ship's walls exactly changes about as many pixels
    each nudge; light whose shadows step per tile changes nothing for some nudges, then a whole tile at once. Fails when
    a nudge changes more than SEAM_RATIO x the row's median (+ SEAM_SLACK) pixels. The frames are the light alone (scene
    verb lightonly). Then films of each drawn frame, the same rule frame to frame: drifting (33 deg, eye on the host and on
    board), turning (33 deg eye on the host, 90 deg on board), and the eye boarding at 33 deg (the camera eases round:
    probe camera_easing). LIGHTSEAM_BEFORE=1: other grids' walls at tile centres, as before."""
    SEAM_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, lines = [], []
    try:
        p.wait_ready()
        verify_start(p)
        p.set_cvar("opendream.engine_light_grids", "true")
        p.set_cvar("opendream.engine_lighting", "true")
        # LIGHTSEAM_BEFORE=1: other grids' walls at tile centres (as before), to see the case fail by hand
        p.set_cvar("opendream.engine_light_pixel_sources", "false" if os.environ.get("LIGHTSEAM_BEFORE") else "true")
        # The frame is the light alone (a white plate under the light plane): a ship's sprites moving change nothing
        p.command("lightonly 1")
        rows = [(a, e, "move") for a in SHIP_ANGLES for e in (0, 1)] + [(33, 0, "turn"), (33, 1, "turn")]
        for angle, eye, kind in rows:
            p.command(f"pose {angle}")
            p.command("lamps 1 1 1")
            p.command(f"eye {eye}")
            step = 1 / SEAM_STEPS
            dx, dy = math.cos(math.radians(angle)) * step, math.sin(math.radians(angle)) * step
            nudge = f"nudge {dx:.5f} {dy:.5f} 0" if kind == "move" else "nudge 0 0 1.5"
            frames, counts = seam_row(p, lambda: settled(p), nudge)
            label = f"{angle} deg {kind}, eye {'on board' if eye else 'on the host'}"
            if counts is None:
                fails.append(f"{case}: {label}: no frame")
                continue
            for i, f in enumerate(frames):
                if f is not None:
                    Image.fromarray(f.astype(np.uint8)).save(SEAM_OUT / f"a{angle}_{kind}_e{eye}_{i}.png")
            median = float(np.median(counts))
            line = f"{label}: changed px a nudge {counts} (median {median:.0f}, most {max(counts)})"
            lines.append(line)
            print(f"  {case}: {line}")
            if max(counts) > SEAM_RATIO * median + SEAM_SLACK:
                fails.append(f"{case}: {label}: light jumps as the ship moves: {line}")

        # Films: the ship drifts and turns (real motion, each drawn frame), and the eye boards it (camera ease)
        for angle, eye, motion in ((33, 0, "drift 2 0.7 0"), (33, 1, "drift 2 0.7 0"), (33, 0, "drift 0 0 20"),
                                   (90, 1, "drift 0 0 20"), (33, 0, "board")):
            p.command("drift 0 0 0")
            p.command(f"pose {angle}")
            p.command("lamps 1 1 1")
            p.command(f"eye {eye}")
            settled(p)
            label = f"film {angle} deg, eye {'on board' if eye else 'on the host'}, {motion}"
            command = "eye 1" if motion == "board" else motion
            frames, times, easing = seam_film(p, command)
            p.command("drift 0 0 0")
            if len(frames) < (3 if motion == "board" else 6):
                fails.append(f"{case}: {label}: {len(frames)} frames")
                continue
            counts = [int((np.abs(a - b).max(axis=2) > SEAM_DIFF).sum()) for a, b in zip(frames, frames[1:])]
            counts = per_time(counts, times)
            if motion == "board":
                # After the eye's jump onto the ship the camera eases round; the light turns with it
                for i in range(len(frames)):
                    Image.fromarray(frames[i].astype(np.uint8)).save(SEAM_OUT / f"film_a{angle}_e{eye}_board_{i}.png")
                turned = int((np.abs(frames[0] - frames[-1]).max(axis=2) > SEAM_DIFF).sum())
                line = f"{label}: {len(counts)} frame pairs, changed px (per frame time) {counts}, first to last {turned}"
                lines.append(line)
                print(f"  {case}: {line}")
                if not easing:
                    fails.append(f"{case}: {label}: no camera ease seen (probe camera_easing)")
                fails += [f"{case}: {label}: {why}: {line}" for why in board_ease_faults(counts, turned)]
                continue
            elif len(counts) > 4:
                # The motion starts somewhere in the first two pairs (the command is not lined up with the frames):
                # their time does not say how far the ship went
                counts = counts[2:]
            for i in range(len(frames)):
                Image.fromarray(frames[i].astype(np.uint8)).save(SEAM_OUT / f"film_a{angle}_e{eye}_{film_kind(motion)}_{i}.png")
            median = float(np.median(counts))
            line = f"{label}: {len(counts)} frame pairs, changed px (per frame time) {counts}, median {median:.0f}, most {max(counts)}"
            lines.append(line)
            print(f"  {case}: {line}")
            if max(counts) > SEAM_RATIO * median + SEAM_SLACK:
                fails.append(f"{case}: {label}: light jumps from one frame to the next: {line}")
        p.command("lightonly 0")
        verify_end(p, case, fails, lines)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (SEAM_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


LAUNCH_OUT = Path(__file__).resolve().parent.parent / "out" / "lightlaunch"
LAUNCH_DARK = 4.0   # mean of 255 the frame may keep after the lit ship flew out of view


def log_wait(log_path, start, rx, timeout=8.0):
    """The first match of rx in the server log after byte start"""
    deadline = time.time() + timeout
    while time.time() < deadline:
        text = Path(log_path).read_bytes()[start:].decode("utf-8", "replace")
        m = re.search(rx, text)
        if m:
            return m
        time.sleep(0.1)
    return None


def run_lightlaunch(case, golden, odh, Probe, ProbeError, server_log):
    """MISC-61 item 1, scenes/lightship, the light alone: the ship docked, its lamp's light given the lamp's turf
    (od_set_light Turf, as tg's source_turf), then the ship undocks and flies 15 tiles north, out of view. The light
    must go with it: the frame by the dock dark again, od_lumcount at the lamp's old host turf 0. Before: the light
    stayed on the host where the ship launched from."""
    LAUNCH_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, lines = [], []
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        log = server_log()
        p.command("lightonly 1")
        p.command("lamps 0 0 0")
        start = log.stat().st_size
        p.command("docked 1")
        if not log_wait(log, start, r"docked 1"):
            fails.append(f"{case}: the ship did not dock")
        start = log.stat().st_size
        p.command("fixlamp 1")
        m = log_wait(log, start, r"fixlamp 1 at (\d+),(\d+),(\d+) lum here ([\d.e-]+)")
        if not m:
            return fails + [f"{case}: no fixlamp line in the server log"]
        lx, ly = int(m.group(1)), int(m.group(2))
        p.command(f"goto_xy {lx - 4} {ly}")
        lit = settled(p)
        start = log.stat().st_size
        p.command("docked 0")
        log_wait(log, start, r"docked 0")
        p.command("nudge 0 15 0")
        after = settled(p)
        start = log.stat().st_size
        p.command(f"lum {lx} {ly}")
        m2 = log_wait(log, start, r"lum \d+,\d+ ([\d.e-]+)")
        lum_after = float(m2.group(1)) if m2 else -1
        for name, img in (("docked", lit), ("flown", after)):
            if img is not None:
                Image.fromarray(img.astype(np.uint8)).save(LAUNCH_OUT / f"{name}.png")
        mean_lit = float(lit.mean()) if lit is not None else -1
        mean_after = float(after.mean()) if after is not None else -1
        line = (f"lamp at host {lx},{ly}: lum docked {float(m.group(4)):.3f}, after the flight {lum_after:.3f}; "
                f"frame mean docked {mean_lit:.1f}, after {mean_after:.1f}")
        lines.append(line)
        print(f"  {case}: {line}")
        if mean_lit < 3 * LAUNCH_DARK:
            fails.append(f"{case}: the docked lamp lit nothing ({mean_lit:.1f}): no test")
        if mean_after > LAUNCH_DARK:
            fails.append(f"{case}: light stayed where the ship launched from (frame mean {mean_after:.1f})")
        if lum_after != 0:
            fails.append(f"{case}: od_lumcount at the lamp's old host turf {lum_after} after the flight (want 0)")

        # The ship's tiles marked lit (od_light_tile, as tg's lighting objects mark them) while docked: the marks go
        # with the turfs. Before: they stayed on the host where the ship launched from, so the host's light was drawn
        # on the empty dock in the ship's shape.
        p.command("pose 0")  # the exact dock pose again (nudges add up rounding)
        start = log.stat().st_size
        p.command("docked 1")
        if not log_wait(log, start, r"docked 1 "):
            fails.append(f"{case}: the ship did not dock again")
        p.command(f"goto_xy {lx - 4} {ly}")
        start = log.stat().st_size
        p.command("masktiles")
        log_wait(log, start, r"masktiles \d+")
        start = log.stat().st_size
        p.command("docked 0")
        log_wait(log, start, r"docked 0")
        p.command("nudge 0 8 0")  # off the dock, its south rows still in view (its light layer is made)
        settled(p)
        rows = p.send("lights")["lines"]
        dock_lit, ship_lit = -1, -1
        for row in rows:
            if not row.startswith("M "):
                continue
            tiles = [t.split(",") for t in re.search(r"lit=(\S*)", row).group(1).split(";") if t]
            lines.append(row[:300])
            if " z=1 " in row:
                dock_lit = sum(1 for tx, ty in tiles if abs(int(tx) - lx) <= 4 and abs(int(ty) - ly) <= 4)
            else:
                ship_lit = len(tiles)
        line = f"light marks: on the empty dock {dock_lit}, on the flying ship's tiles in view {ship_lit}"
        lines.append(line)
        print(f"  {case}: {line}")
        if dock_lit != 0:
            fails.append(f"{case}: {dock_lit} light marks (od_light_tile) stayed on the dock the ship left")
        if ship_lit < 1:
            fails.append(f"{case}: the flying ship's tiles have no light marks ({ship_lit})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (LAUNCH_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


DOCK_OUT = Path(__file__).resolve().parent.parent / "out" / "lightdock"
DOCK_SHARE = 0.1    # the largest one-frame change with the fade, against the one without (the jump of the dock)


def run_lightdock(case, golden, odh, Probe, ProbeError):
    """scenes/lightship, the light alone (verb lightonly), all 3 lamps, eye on the host, pose 0: the ship docks where it
    flies and leaves again. Its walls go from another grid's (exact shadows per pixel) to the host's tiles (tg's view)
    and back, so the hull-corner shadows change at once. With opendream.engine_light_dock_fade the light before is
    mixed into the light after for a short time: the largest change between two drawn frames must be at most
    DOCK_SHARE of the change with the fade off (measured in the same run), which must be a real jump."""
    DOCK_OUT.mkdir(parents=True, exist_ok=True)
    fails, lines, most = [], [], {}
    # A scene each: the ship docks again at the same port only from the start
    for fade in ("false", "true"):
        p = Probe("odprobe", timeout=10)
        odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
        try:
            p.wait_ready()
            p.set_cvar("opendream.engine_lighting", "true")
            p.set_cvar("opendream.engine_light_dock_fade", fade)
            p.command("lightonly 1")
            p.command("seeall 1")
            p.command("pose 0")
            p.command("lamps 1 1 1")
            p.command("eye 0")
            for step in ("docked 1", "docked 0"):
                time.sleep(1.0)  # the dock and the ship take some ticks to settle on the server
                before = settled(p)
                fades = p.send("status").get("light_fades") or 0
                # Many frames, few kept (only those that changed): the server's dock comes some ticks later
                dump = p.dir / "framedump"
                for f in dump.glob("*.png"):
                    f.unlink()
                p.framedump(900, 60, step)
                files = sorted(dump.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
                frames = [np.asarray(Image.open(f).convert("RGB")).astype(np.int16) for f in files]
                # The first dumped frame can already be after the change
                if before is not None and frames and before.shape == frames[0].shape:
                    frames.insert(0, before)
                counts = [int((np.abs(a - b).max(axis=2) > SEAM_DIFF).sum()) for a, b in zip(frames, frames[1:])]
                fades = (p.send("status").get("light_fades") or 0) - fades
                for i, f in enumerate(frames):
                    Image.fromarray(f.astype(np.uint8)).save(DOCK_OUT / f"fade{fade}_{step.replace(' ', '')}_{i}.png")
                label = f"fade {'on' if fade == 'true' else 'off'}, {'dock' if step.endswith('1') else 'leave'}"
                most[(fade, step)] = max(counts or [0])
                line = f"{label}: changed px a frame {counts} (most {most[(fade, step)]}), fades started {fades}"
                lines.append(line)
                print(f"  {case}: {line}")
                if len(frames) < 2:
                    fails.append(f"{case}: {label}: the light did not change")
                if fade == "true" and fades < 1:
                    fails.append(f"{case}: {label}: no fade started")
        except ProbeError as e:
            fails.append(f"{case}: probe: {e}")
        odh("stop", "all")
    for step in ("docked 1", "docked 0"):
        off, on = most.get(("false", step), 0), most.get(("true", step), 0)
        if off < 1000:
            fails.append(f"{case}: {step}: without the fade the dock changes only {off} px at once (no jump to ease)")
        elif on > DOCK_SHARE * off:
            fails.append(f"{case}: {step}: with the fade {on} px change in one frame, without {off} (want at most "
                         f"{DOCK_SHARE:.0%})")
    (DOCK_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


HELD_OUT = Path(__file__).resolve().parent.parent / "out" / "lightheld"
HELD_DIFF = 8       # of 255: a pixel the held dock may change against the same pose in flight
HELD_SHARE = 0.002  # of the frame's pixels


def run_lightheld(case, golden, odh, Probe, ProbeError):
    """SHUTTLE-24 stage 4: scenes/lightship, all 3 lamps, pose 0, the light alone. A dock held as its own grid
    (dock_merge 0) keeps the ship a grid, so engine light, cast shadows (light_look 1) and line of sight (rays) across
    the seam must draw as in flight at the same pose, from the host (eye 0, 2) and on board (eye 1). Frames flying and
    held: at most HELD_SHARE of the pixels differ by more than HELD_DIFF."""
    HELD_OUT.mkdir(parents=True, exist_ok=True)
    fails, lines = [], []
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.engine_light_dock_fade", "false")
        p.command("lightonly 1")
        p.command("pose 0")
        p.command("lamps 1 1 1")
        # LIGHTHELD_MERGE=1: the old merge dock (the ship's walls become host tiles), to show what the case catches
        p.command("held 0" if os.environ.get("LIGHTHELD_MERGE") == "1" else "held 1")
        for look, rays in ((0, 0), (1, 0), (1, 1)):
            p.set_cvar("opendream.light_look", str(look))
            p.command(f"rays {rays}")
            for eye in (0, 1, 2):
                p.command(f"eye {eye}")
                time.sleep(1.0)
                flying = settled(p)
                p.command("docked 1")
                time.sleep(1.5)
                held = settled(p)
                p.command("docked 0")
                time.sleep(1.0)
                label = f"look {look} rays {rays} eye {eye}"
                if flying is None or held is None or flying.shape != held.shape:
                    fails.append(f"{case}: {label}: no frame")
                    continue
                Image.fromarray(flying.astype(np.uint8)).save(HELD_OUT / f"l{look}r{rays}e{eye}_flying.png")
                Image.fromarray(held.astype(np.uint8)).save(HELD_OUT / f"l{look}r{rays}e{eye}_held.png")
                off = int((np.abs(flying - held).max(axis=2) > HELD_DIFF).sum())
                share = off / (flying.shape[0] * flying.shape[1])
                lines.append(f"{label}: {off} px off ({share:.4f}), mean flying {flying.mean():.1f} held {held.mean():.1f}")
                if share > HELD_SHARE:
                    fails.append(f"{case}: {label}: held dock draws {off} px ({share:.4f}) off the same pose in flight")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    for l in lines:
        print(f"  {case}: {l}")
    return fails


LOOK_OUT = Path(__file__).resolve().parent.parent / "out" / "lightlook"
LOOK_CORNER = 6     # of 255: the SS14 look against the tg look at tile corners away from walls


def look_drawn(p, ss14, timeout=5.0):
    """Waits until the last drawn frame has the look asked for: the SS14 look draws its lamps per pixel (probe
    lights14), the tg look none. A frame sampled before that showed the old look."""
    deadline = time.time() + timeout
    while time.time() < deadline:
        if (p.send("status").get("lights14", 0) > 0) == ss14:
            return
        time.sleep(0.05)


def run_lightlook(case, golden, odh, Probe, ProbeError):
    """PERF-11 C, the SS14 look (cvar opendream.light_look 1, menu OpenDream > SS14 light look), scenes/lightship, the light
    alone (verb lightonly). The eye 1 out from the hole on the host, the host lamp 2 out: at the eye tile's west corners
    (no wall within a tile) the SS14 look's level is the tg look's within LOOK_CORNER (tg's falloff at the same point;
    the tg look rounds to 1/64). On board behind a hull wall from a host lamp: dark (as the tg look). The probe counts
    one light drawn per pixel per lamp. Nudges of 1/8 tile at 33 degrees: no jump (lightseam's rule)."""
    LOOK_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, lines = [], []

    def shot():
        img = settled(p)
        for _ in range(8):
            if img is not None and img.mean() > 1:
                break
            time.sleep(0.3)
            img = settled(p)
        return img

    try:
        p.wait_ready()
        verify_start(p)
        p.set_cvar("opendream.engine_light_grids", "true")
        p.set_cvar("opendream.engine_lighting", "true")
        p.command("lightonly 1")
        for angle in (0, 33):
            p.command(f"pose {angle}")
            p.command("lamps 1 0 0")
            p.command("eye 0")
            p.set_cvar("opendream.light_look", "0")
            look_drawn(p, False)
            tg = shot()
            p.set_cvar("opendream.light_look", "1")
            look_drawn(p, True)
            ss = shot()
            drawn = p.send("status").get("lights14")
            if tg is None or ss is None:
                fails.append(f"{case}: {angle}: no frame")
                continue
            Image.fromarray(tg.astype(np.uint8)).save(LOOK_OUT / f"a{angle}_tg.png")
            Image.fromarray(ss.astype(np.uint8)).save(LOOK_OUT / f"a{angle}_ss14.png")
            h, w = tg.shape[:2]
            t = min(w, h) / 11
            cx, cy = w / 2, h / 2
            diffs = []
            for sy in (-1, 1):
                px, py = int(round(cx - t / 2)), int(round(cy + sy * t / 2))
                a = tg[py - 1:py + 2, px - 1:px + 2].mean()
                b = ss[py - 1:py + 2, px - 1:px + 2].mean()
                diffs.append((round(float(a), 1), round(float(b), 1)))
            worst = max(abs(a - b) for a, b in diffs)
            line = f"{angle} deg: eye tile west corners tg / SS14 {diffs}; lights drawn per pixel {drawn}"
            lines.append(line)
            print(f"  {case}: {line}")
            if drawn != 1:
                fails.append(f"{case}: {angle}: {drawn} lights drawn per pixel, want 1")
            if worst > LOOK_CORNER:
                fails.append(f"{case}: {angle}: the looks differ at the corners: {line}")
            if np.array_equal(tg, ss):
                fails.append(f"{case}: {angle}: the SS14 look is the tg look")
            # On board, a host lamp outside the hull wall: the tile behind the wall stays dark
            p.command("lamps 0 1 0")
            p.command("eye 1")
            img = shot()
            if img is not None:
                h, w = img.shape[:2]
                t = min(w, h) / 11
                box = img[int(h / 2 + 2 * t) - 4:int(h / 2 + 2 * t) + 5, int(w / 2) - 4:int(w / 2) + 5]
                behind = float(box.mean())
                Image.fromarray(img.astype(np.uint8)).save(LOOK_OUT / f"a{angle}_ss14_board_wall.png")
                line = f"{angle} deg: SS14 look, on board behind the hull wall {behind:.1f}"
                lines.append(line)
                print(f"  {case}: {line}")
                if behind > DARK_MAX:
                    fails.append(f"{case}: {angle}: the SS14 look lights through the hull wall: {line}")
        # No jump as the ship moves
        p.command("pose 33")
        p.command("lamps 1 1 1")
        p.command("eye 0")
        step = 1 / SEAM_STEPS
        dx, dy = math.cos(math.radians(33)) * step, math.sin(math.radians(33)) * step
        frames, counts = seam_row(p, lambda: settled(p), f"nudge {dx:.5f} {dy:.5f} 0")
        if counts is None:
            fails.append(f"{case}: nudges: no frame")
        else:
            median = float(np.median(counts))
            line = f"SS14 look, 33 deg nudges: changed px {counts} (median {median:.0f})"
            lines.append(line)
            print(f"  {case}: {line}")
            if max(counts) > SEAM_RATIO * median + SEAM_SLACK:
                fails.append(f"{case}: light jumps as the ship moves: {line}")
        p.set_cvar("opendream.light_look", "0")
        # PERF-11 B shading: with the SS14 vision mode the eye on board sees the host only through the hole; the
        # shading is drawn on the light plane (probe fov_drawn) and the host beside the hull is dark
        p.command("pose 0")
        p.command("lamps 1 1 1")
        p.command("eye 1")
        off = shot()
        p.command("rays 1")
        time.sleep(0.5)
        on = shot()
        drawn = p.send("status").get("fov_drawn")
        p.command("rays 0")
        if off is None or on is None:
            fails.append(f"{case}: rays: no frame")
        else:
            Image.fromarray(on.astype(np.uint8)).save(LOOK_OUT / "rays_board.png")
            h, w = on.shape[:2]
            t = min(w, h) / 11
            # Host 2 tiles west of the eye and 2 north: past the hull wall, out of the hole's lane
            y0, x0 = int(h / 2 - 2 * t), int(w / 2 - 2 * t)
            a = float(off[y0 - 4:y0 + 5, x0 - 4:x0 + 5].mean())
            b = float(on[y0 - 4:y0 + 5, x0 - 4:x0 + 5].mean())
            line = f"SS14 vision on board: host past the hull wall {a:.1f} -> {b:.1f}; shading drawn {drawn}"
            lines.append(line)
            print(f"  {case}: {line}")
            # The hidden host is black
            if not drawn or b > 2 or a < 20:
                fails.append(f"{case}: {line}")
        p.command("lightonly 0")
        verify_end(p, case, fails, lines)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (LOOK_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


SMALL_OUT = Path(__file__).resolve().parent.parent / "out" / "lightsmall"
SMALL_GOLDEN = Path(__file__).resolve().parent / "golden" / "light_small.txt"  # recorded in BYOND with the light_small case
SMALL_LAMPS = {"switch": (1.4, 1, 0), "airalarm": (1.5, 1, 0), "display": (1.5, 0.7, 0), "firealarm": (1.6, 1, 0),
               "firealarm_hung": (1.6, 1, 0.5), "firealarm_on": (2.5, 1.5, 0), "r3": (3, 1, 0), "r5": (5, 1, 0),
               "r7": (7, 0.8, 0)}
SMALL_TILE_MAX = {0: 3.0, 1: 6.0}  # max difference from BYOND's tile average for each look, out of 255


def tile_means(img, n=15):
    """Average brightness of each tile in a square n-tile view, starting from the north row"""
    h, w = img.shape[:2]
    t = min(h, w) / n
    x0, y0 = (w - t * n) / 2, (h - t * n) / 2
    g = img.astype(np.float64).mean(axis=2)
    return np.array([[g[round(y0 + j * t):round(y0 + (j + 1) * t), round(x0 + i * t):round(x0 + (i + 1) * t)].mean()
                      for i in range(n)] for j in range(n)])


def run_lightsmall(case, golden, odh, Probe, ProbeError):
    """Compares small and large tg lights to BYOND, one at a time on an open floor, in both looks"""
    SMALL_OUT.mkdir(parents=True, exist_ok=True)
    want = {}
    for line in SMALL_GOLDEN.read_text("utf-8").splitlines():
        if "\t" in line:
            name, row = line.split("\t")
            want.setdefault(name.split()[0], []).append([int(v) * 0.255 for v in row.split()])
    p = Probe("odprobe", timeout=10)
    odh("scene", "enginelight", 520, 540, "--od-only", "--wait", 0, "-D", "ENGINE", "-D", "SMALL", "--cvar", p.cvar)
    fails, lines = [], []
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        last = {}
        for name, (rng, power, offy) in SMALL_LAMPS.items():
            ref = np.array(want[name])
            p.command(f"small {rng} {power} {offy}")
            for look in (0, 1):
                p.set_cvar("opendream.light_look", str(look))
                look_drawn(p, look == 1)
                deadline = time.time() + 5
                img = settled(p)
                while time.time() < deadline and (img is None or np.array_equal(img, last.get(look))):
                    img = settled(p)
                last[look] = img
                if img is None:
                    fails.append(f"{case}: {name}: no frame")
                    continue
                Image.fromarray(img.astype(np.uint8)).save(SMALL_OUT / f"{name}_look{look}.png")
                got = tile_means(img)
                worst = float(np.abs(got - ref).max())
                line = (f"{name} range {rng} power {power} look {look}: BYOND / OD at 0-4 tiles east "
                        + ", ".join(f"{ref[7, 7 + d]:.0f}/{got[7, 7 + d]:.0f}" for d in range(5))
                        + f", diagonal {ref[6, 8]:.0f}/{got[6, 8]:.0f}; worst tile off by {worst:.1f}")
                lines.append(line)
                print(f"  {case}: {line}")
                if worst > SMALL_TILE_MAX[look]:
                    fails.append(f"{case}: light is not as bright as BYOND's: {line}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (SMALL_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


ROOMS_OUT = Path(__file__).resolve().parent.parent / "out" / "lightrooms"
SOFT_STEP_MAX = 0.16  # max difference between neighboring pixels of a soft edge, relative to the full light
CORNER_SHARE = 0.5    # min brightness of a corner wall relative to the wall next to it


def run_lightrooms(case, golden, odh, Probe, ProbeError):
    """Checks walls, corners, hidden tiles and feathered edges in two rooms joined by a doorway (Cast shadows look)"""
    ROOMS_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "enginelight", 520, 540, "--od-only", "--wait", 0, "-D", "ENGINE", "-D", "SMALL", "--cvar", p.cvar)
    fails, lines = [], []

    def shot(name, *lamps):
        p.command("nolamps")
        for lamp in lamps:
            p.command("lamp " + " ".join(str(v) for v in lamp))
        deadline = time.time() + 5
        while time.time() < deadline and p.send("status").get("lights14") != len(lamps):
            time.sleep(0.05)
        img = settled(p)
        if img is not None:
            Image.fromarray(img.astype(np.uint8)).save(ROOMS_OUT / f"{name}.png")
        return img

    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", "1")
        p.set_cvar("opendream.light_wall_fade", "false")
        p.command("room")
        img = shot("corner", (4, 9, 8, 1, 0, 0))
        got = tile_means(img)
        for x, y, nx, ny in ((1, 12, 2, 12), (7, 12, 6, 12), (1, 4, 2, 4), (7, 4, 6, 4)):
            corner, beside = got[15 - y, x - 1], got[15 - ny, nx - 1]
            line = f"corner wall {x},{y}: {corner:.0f}, the wall beside it {beside:.0f}"
            lines.append(line)
            print(f"  {case}: {line}")
            if beside < 20 or corner < CORNER_SHARE * beside:
                fails.append(f"{case}: a room's corner is dark between lit walls: {line}")

        # Walls should match the tg look with Walls fade on, and the floor next to them with it off
        t = min(img.shape[:2]) / 15
        x0, y0 = (img.shape[1] - 15 * t) / 2, (img.shape[0] - 15 * t) / 2
        row, col = round(y0 + 4 * t), slice(int(x0 + 3 * t + 4), int(x0 + 4 * t - 4))  # where wall 4,12 meets floor 4,11
        wall, floor = img[row - 4:row - 1, col].mean(), img[row + 1:row + 4, col].mean()
        p.set_cvar("opendream.light_wall_fade", "true")
        faded = got
        deadline = time.time() + 5
        while time.time() < deadline and np.allclose(faded, got):
            faded = tile_means(settled(p))
        p.set_cvar("opendream.light_wall_fade", "false")
        p.set_cvar("opendream.light_look", "0")
        look_drawn(p, False)
        tg = tile_means(settled(p))
        p.set_cvar("opendream.light_look", "1")
        look_drawn(p, True)
        line = (f"wall 4,12: at the floor's edge {wall:.0f}, the floor {floor:.0f}; whole tile {got[3, 3]:.0f}, with Walls "
                f"fade {faded[3, 3]:.0f}, tg look {tg[3, 3]:.0f}")
        lines.append(line)
        print(f"  {case}: {line}")
        if abs(wall - floor) > 0.1 * floor:
            fails.append(f"{case}: a wall is not as bright as the floor beside it: {line}")
        if abs(faded[3, 3] - tg[3, 3]) > 0.15 * tg[3, 3]:
            fails.append(f"{case}: Walls fade: not as bright as the tg look's wall: {line}")

        p.set_cvar("opendream.light_feather", "0.5")
        img = shot("edge", (2, 8, 14, 1.5, 0, 0))
        g = img.astype(np.float64).mean(axis=2)
        t = min(g.shape) / 15
        # Look at floor columns 11-12, using the row through the middle of the doorway as full light
        worst = 0.0
        for x in range(int(10.1 * t), int(11.9 * t)):
            col = g[int(3.1 * t):int(10.9 * t), x]
            worst = max(worst, float(np.abs(np.diff(col)).max() / max(g[int(7.5 * t), x], 1)))
        line = f"soft edge past the doorway: largest step {worst:.2f} of the light there"
        lines.append(line)
        print(f"  {case}: {line}")
        if worst > SOFT_STEP_MAX:
            fails.append(f"{case}: the soft shadow edge is made of hard wedges: {line}")
        p.set_cvar("opendream.light_feather", "0")

        # Put the lamp on a hidden tile, with a sprite from a seen tile hanging over it
        p.command('walls "' + " ".join(f"{x},{y}" for x, y in [(6, y) for y in range(1, 16) if y != 8]) + '"')
        p.command("nolamps")
        p.command("sees 0")
        time.sleep(0.5)
        rows = p.send("tiles")["rows"]
        eye_row = next(i for i, r in enumerate(rows) if "@" in r)
        eye_col = rows[eye_row].index("@")
        spots = [(8 + i - eye_col, 8 + eye_row - j) for j, r in enumerate(rows) for i in range(1, len(r) - 1)
                 if r[i] == "." and r[i + 1] == " "]
        spots = [(x, y) for x, y in spots if 2 <= x <= 5 and 2 <= y <= 14]
        if not spots:
            fails.append(f"{case}: no seen floor beside a hidden one (scene): {rows}")
            return fails
        x, y = spots[0]
        p.command(f"overhang {x} {y}")
        p.command(f"lamp {x + 1} {y} 2 1 0 0")
        for look in ("0", "1"):
            p.set_cvar("opendream.light_look", look)
            time.sleep(0.5)
            look_drawn(p, look == "1")
            img = settled(p)
            Image.fromarray(img.astype(np.uint8)).save(ROOMS_OUT / f"hidden_look{look}.png")
            t = min(img.shape[:2]) / 15
            x0, y0 = (img.shape[1] - 15 * t) / 2, (img.shape[0] - 15 * t) / 2
            r = slice(int(y0 + (15 - y) * t) + 6, int(y0 + (16 - y) * t) - 6)
            over = img[r, int(x0 + x * t) + 2:int(x0 + x * t) + 7].mean()
            seen = img[r, int(x0 + x * t) - 7:int(x0 + x * t) - 2].mean()
            line = f"hidden lamp beside {x},{y}, look {look}: seen tile {seen:.0f}, the sprite's part over the hidden tile {over:.0f}"
            lines.append(line)
            print(f"  {case}: {line}")
            if over > 2 or seen < 20:
                fails.append(f"{case}: light on a hidden tile shows: {line}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (ROOMS_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


EDGE_OUT = Path(__file__).resolve().parent.parent / "out" / "lightedges"
EDGE_JUMP_MAX = 0.18  # max difference between neighboring pixels of a soft edge, relative to the full light
EDGE_STEP_SEEN = 0.03  # how much a jump has to stick out from the ones next to it to be visible
EDGE_WIDTH_MIN = 6    # pixels between 5% and 95% light


def edge_shapes(x):
    """Walls starting at column x of the 15x15 map, for a lamp west of them on row 8"""
    rows = range(1, 16)
    return {
        "corner": [(i, y) for i in (x, x + 1, x + 2) for y in range(1, 8)],
        "wallend": [(x, y) for y in range(9, 16)],
        "pillar": [(x, 9)],
        "doorway": [(x, y) for y in rows if y != 8],
        "window": [(x, y) for y in rows if y not in (7, 10)],
        "diagonal": [(x + i, 7 - i) for i in range(5)],
    }


def shadow_ramps(img, open_img, walls):
    """Finds the shadow edges in a frame: (width, levels, largest jump, largest visible step, line, first pixel, is column)"""
    n = 15
    t = min(img.shape[:2]) // n
    left, top = (img.shape[1] - n * t) // 2, (img.shape[0] - n * t) // 2
    open_g = open_img.astype(np.float64).mean(axis=2)
    seen = img.astype(np.float64).mean(axis=2) / np.maximum(open_g, 1)
    good = open_g > 50
    for x, y in walls:
        y0, x0 = top + (n - y) * t, left + (x - 1) * t
        good[max(0, y0 - t // 2):y0 + t + t // 2, max(0, x0 - t // 2):x0 + t + t // 2] = False
    out = []
    for s, g, o in ((seen, good, open_g), (seen.T, good.T, open_g.T)):
        for row, (line, ok) in enumerate(zip(s, g)):
            at, end = 1, len(line)
            while at < end:
                if not ok[at] or not ok[at - 1] or 0.05 <= line[at - 1] <= 0.95:
                    at += 1
                    continue
                start, first = at - 1, line[at - 1] < 0.05
                while at < end and ok[at] and 0.05 <= line[at] <= 0.95:
                    at += 1
                if at < end and ok[at] and (line[at] < 0.05) != first:
                    ramp = line[start:at + 1]
                    jumps = np.abs(np.diff(ramp))
                    beside = np.pad(jumps, 1)
                    step = float((jumps - np.maximum(beside[:-2], beside[2:]) - 2 / o[row, start + 1:at + 1]).max())
                    out.append((len(jumps), len(np.unique(np.round(ramp, 3))), float(jumps.max()), step, row, start, s is not seen))
                at += 1
    return out


def run_lightedges(case, golden, odh, Probe, ProbeError):
    """Checks that feathered shadow edges fade without visible steps, for different wall shapes and lamp distances"""
    EDGE_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "enginelight", 480, 480, "--od-only", "--wait", 0, "-D", "ENGINE", "-D", "SMALL", "--cvar", p.cvar)
    fails, lines = [], []
    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", "1")
        p.set_cvar("opendream.light_feather", "0.5")
        p.set_cvar("opendream.light_size", "0")  # lampsize checks the size of lamps
        last = None
        for place, lamp_x, at, rng in (("near", 4, 6, 8), ("near", 4, 6, 14), ("far", 2, 9, 16)):
            p.command("nolamps")
            p.command(f"lamp {lamp_x} 8 {rng} 1 0 0")
            p.command("walls none")
            open_img = None
            for shape, walls in [("open", [])] + list(edge_shapes(at).items()):
                walls = [w for w in walls if 1 <= w[0] <= 15 and 1 <= w[1] <= 15]
                if walls:
                    p.command('walls "' + " ".join(f"{x},{y}" for x, y in walls) + '"')
                img = settled(p)
                deadline = time.time() + 5
                while time.time() < deadline and last is not None and np.array_equal(img, last):
                    img = settled(p)
                last = img
                name = f"{shape}_{place}_{rng}"
                Image.fromarray(img.astype(np.uint8)).save(EDGE_OUT / f"{name}.png")
                if not walls:
                    open_img = img
                    continue
                ramps = shadow_ramps(img, open_img, walls + ([(at, 7), (at, 10)] if shape == "window" else []))
                if len(ramps) < 10:
                    fails.append(f"{case}: {name}: {len(ramps)} runs across a shadow edge, want 10 or more")
                    continue
                width = np.array([r[0] for r in ramps])
                jump = np.array([r[2] for r in ramps])
                step = max(r[3] for r in ramps)
                line = (f"{name}: {len(ramps)} runs across an edge, width {width.min()}-{width.max()} px (median "
                        f"{np.median(width):.0f}), levels / px {np.median([r[1] / (r[0] + 1) for r in ramps]):.2f}, "
                        f"largest jump {jump.max():.2f} at {max(ramps, key=lambda r: r[2])[4:]}, largest step "
                        f"{max(step, 0):.3f} at {max(ramps, key=lambda r: r[3])[4:]}")
                lines.append(line)
                print(f"  {case}: {line}")
                if jump.max() > EDGE_JUMP_MAX or step > EDGE_STEP_SEEN or width.min() < EDGE_WIDTH_MIN:
                    fails.append(f"{case}: a shadow edge has steps or is too narrow: {line}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (EDGE_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


SIZE_OUT = Path(__file__).resolve().parent.parent / "out" / "lampsize"


def ramp_width(img, open_img, y, x0, x1, across=True):
    """Pixels between 10% and 90% of the light along a row (or column) of tile coordinates, from x0 to x1"""
    n = 15
    t = min(img.shape[:2]) / n
    left, top = (img.shape[1] - n * t) / 2, (img.shape[0] - n * t) / 2
    g = img.astype(np.float64).mean(axis=2) / np.maximum(open_img.astype(np.float64).mean(axis=2), 1)
    if across:
        line = g[int(top + (n + 0.5 - y) * t), int(left + (x0 - 0.5) * t):int(left + (x1 - 0.5) * t)]
    else:
        line = g[int(top + (n + 0.5 - x1) * t):int(top + (n + 0.5 - x0) * t), int(left + (y - 0.5) * t)]
    return int(((line > 0.1) & (line < 0.9)).sum())


def run_lampsize(case, golden, odh, Probe, ProbeError):
    """Checks that a lamp's size softens its shadows more the further they are from the wall, and lights nothing behind it"""
    SIZE_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "enginelight", 480, 480, "--od-only", "--wait", 0, "-D", "ENGINE", "-D", "SMALL", "--cvar", p.cvar)
    fails, lines = [], []

    def shot(name, lamp, walls):
        p.command("nolamps")
        p.command('walls "' + " ".join(f"{x},{y}" for x, y in walls) + '"' if walls else "walls none")
        deadline = time.time() + 5
        while time.time() < deadline and p.send("status").get("lights14") != 0:
            time.sleep(0.05)
        p.command("lamp " + " ".join(str(v) for v in lamp))
        while time.time() < deadline and p.send("status").get("lights14") != 1:
            time.sleep(0.05)
        img = settled(p)
        Image.fromarray(img.astype(np.uint8)).save(SIZE_OUT / f"{name}.png")
        return img

    try:
        p.wait_ready()
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_look", "1")
        p.set_cvar("opendream.light_feather", "0.5")
        # name, lamp, walls, and the lines across the edge near and far from the wall
        corner = [(x, 7) for x in range(6, 16)]
        door = [(8, y) for y in range(1, 16) if y != 8]
        for name, lamp, walls, near, far in (
                ("corner", (3, 10, 14, 1.5, 0, 0), corner, (6, 4, 9, True), (2, 5, 13, True)),
                ("doorway", (4, 8, 14, 1.5, 0, 0), door, (9, 8, 12, False), (14, 8, 14, False))):
            widths = {}
            for size in ("0", "0.1"):
                p.set_cvar("opendream.light_size", size)
                full = shot(f"{name}_open_{size}", lamp, [])
                img = shot(f"{name}_{size}", lamp, walls)
                widths[size] = ramp_width(img, full, *near), ramp_width(img, full, *far)
            jump = max(r[2] for r in shadow_ramps(img, full, walls))
            line = (f"{name}: edge width near and far from the wall {widths['0.1']} px, with size 0 {widths['0']}, largest "
                    f"jump {jump:.2f}")
            lines.append(line)
            print(f"  {case}: {line}")
            if widths["0.1"][1] < 1.5 * widths["0.1"][0] or widths["0.1"][1] < 1.3 * widths["0"][1]:
                fails.append(f"{case}: the edge isn't wider further from the wall: {line}")
            if jump > EDGE_JUMP_MAX:
                fails.append(f"{case}: the edge has steps: {line}")

        # Feathering must go gradually from hard to soft shadows, for a medium lamp and a big one
        p.set_cvar("opendream.light_size", "0.1")
        for reach, row in ((8, 5), (14, 3)):
            widths = {}
            for feather in ("0", "0.05", "0.25", "0.5", "1"):
                p.set_cvar("opendream.light_feather", feather)
                full = shot(f"feather_open_{reach}_{feather}", (3, 10, reach, 1.5, 0, 0), [])
                img = shot(f"feather_{reach}_{feather}", (3, 10, reach, 1.5, 0, 0), corner)
                widths[feather] = ramp_width(img, full, row, 5, 13)
            line = f"range {reach}: edge width by light_feather {widths}"
            lines.append(line)
            print(f"  {case}: {line}")
            if widths["0"] > 2 or widths["0.05"] > 0.25 * widths["0.5"] or not 0.35 < widths["0.25"] / widths["0.5"] < 0.7 or \
                    widths["1"] < 1.4 * widths["0.5"]:
                fails.append(f"{case}: the soft edge doesn't follow light_feather: {line}")

        # The biggest lamp, right at walls it could reach past
        p.set_cvar("opendream.light_feather", "1")
        p.set_cvar("opendream.light_size", "1")
        whole = [(8, y) for y in range(1, 16)]
        diagonal = [(8, y) for y in range(8, 16)] + [(9, y) for y in range(1, 8)]
        for name, lamp, walls in (("wall", (7, 8, 14, 2, 0.4, 0), whole), ("step", (8, 7, 14, 2, 0.4, 0.4), diagonal),
                                  ("inwall", (8, 8, 14, 2, 0, 0), whole + [(9, y) for y in range(1, 16)])):
            img = shot(f"behind_{name}", lamp, walls)
            t = min(img.shape[:2]) / 15
            left = (img.shape[1] - 15 * t) / 2
            behind = float(img[:, int(left + 9 * t) + 2:].max())
            line = f"{name}: brightest place behind it {behind:.0f}, in front {img[:, :int(left + 7 * t)].max()}"
            lines.append(line)
            print(f"  {case}: {line}")
            if behind > 0 or img.max() < 50:
                fails.append(f"{case}: light behind a wall: {line}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (SIZE_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


def run_lampship(case, golden, odh, Probe, ProbeError):
    """Big lamps by a turned ship's hull: they light the inside through the hole in it, but not through its walls"""
    SIZE_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def level(lamps, dy):
        p.command(f"lamps {lamps}")
        time.sleep(0.3)
        img = settled(p)
        t = min(img.shape[:2]) / 11
        x, y = img.shape[1] / 2, img.shape[0] / 2 + dy * t
        return float(img[int(y) - 4:int(y) + 5, int(x) - 4:int(x) + 5].mean()), img

    try:
        p.wait_ready()
        for name, value in (("engine_lighting", "true"), ("light_look", "1"), ("light_feather", "0.5")):
            p.set_cvar("opendream." + name, value)
        p.command("eye 1")
        for angle in (0, 33):
            p.command(f"pose {angle}")
            for size in ("0", "0.1", "1"):
                p.set_cvar("opendream.light_size", size)
                dark, _ = level("0 0 0", 0)
                dark_wall, _ = level("0 0 0", 2)
                hole, img = level("1 0 0", 0)
                Image.fromarray(img.astype(np.uint8)).save(SIZE_OUT / f"ship_{angle}_hole_{size}.png")
                wall, img = level("0 1 0", 2)
                Image.fromarray(img.astype(np.uint8)).save(SIZE_OUT / f"ship_{angle}_wall_{size}.png")
                line = f"ship at {angle}, size {size}: by the hole {dark:.0f} to {hole:.0f}, behind the wall {dark_wall:.0f} to {wall:.0f}"
                print(f"  {case}: {line}")
                if hole < dark + 10 or wall > dark_wall + 1:
                    fails.append(f"{case}: {line}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            for name, value in (("light_look", "0"), ("light_feather", "0"), ("light_size", "0.1"), ("engine_lighting", "false")):
                p.set_cvar("opendream." + name, value)
        except ProbeError:
            pass
    return fails


WALLS_OUT = Path(__file__).resolve().parent.parent / "out" / "lightwalls"
WALL_SIDE_SHARE = 0.75   # a lit wall's far quarter against its near quarter, at least


def wall_quarters(img, x, y):
    """Mean of the west and east quarter (inner rows) of host tile (x, y) in a frame of the 11-tile view round 14,30"""
    h, w = img.shape[:2]
    t = min(w, h) / 11
    x0 = w / 2 + (x - 14 - 0.5) * t
    y0 = h / 2 - (y - 30 + 0.5) * t
    q = t / 4
    g = img.astype(np.float64).max(axis=2)
    rows = slice(int(y0 + q), int(y0 + 3 * q))
    west = float(g[rows, int(x0 + 2):int(x0 + q)].mean())
    east = float(g[rows, int(x0 + 3 * q):int(x0 + t - 2)].mean())
    return west, east


def run_lightwalls(case, golden, odh, Probe, ProbeError):
    """The SS14 look and the SS14 vision shading on walls, scenes/lightship verb column: a host wall column at x 12
    (gap at 12,29), a lamp at 13,27 east of it, the light alone (lightonly). A wall tile the lamp lights (tg look: its
    whole square) is lit through its square in the SS14 look: its west quarter at least WALL_SIDE_SHARE of its east
    quarter (the side the lamp is on). Before: the lines to the far corners passed the walls beside it in the column,
    and the west half was dark (streaks down a lit wall row)."""
    WALLS_OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=10)
    odh("scene", "lightship", 420, 440, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, lines = [], []
    try:
        p.wait_ready()
        verify_start(p)
        p.set_cvar("opendream.engine_light_grids", "true")
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_wall_fade", "false")
        p.command("lightonly 1")
        p.command("lamps 0 0 0")
        p.command("column 1")
        # The lamp beside the column, then its light moved onto the wall (as tg's wall lights hang)
        for lamp, ox in (("beside", "0"), ("hung", "-0.6")):
            p.command(f"colamp 13 27 {ox}")
            shots = {}
            for look in ("0", "1"):
                p.set_cvar("opendream.light_look", look)
                time.sleep(0.3)
                img = settled(p)
                shots[look] = img
                if img is not None:
                    Image.fromarray(img.astype(np.uint8)).save(WALLS_OUT / f"column_{lamp}_look{look}.png")
            tg, ss = shots.get("0"), shots.get("1")
            if tg is None or ss is None:
                fails.append(f"{case}: {lamp}: no frame")
                continue
            for y in (25, 26, 28, 30, 31):
                tw, te = wall_quarters(tg, 12, y)
                sw, se = wall_quarters(ss, 12, y)
                line = (f"lamp {lamp}, wall 12,{y}: west / east quarter tg look {tw:.0f} / {te:.0f}, SS14 look "
                        f"{sw:.0f} / {se:.0f}")
                lines.append(line)
                print(f"  {case}: {line}")
                if te > 20 and se > 20 and sw < WALL_SIDE_SHARE * se:
                    fails.append(f"{case}: the SS14 look leaves a lit wall's far side dark: {line}")
                if te > 20 and se < 0.5 * te:
                    fails.append(f"{case}: the SS14 look leaves a wall the tg look lights dark: {line}")
        # Through the gap: the lamp at 14,29, the wedge of light on the floor west of the column (all drawn: xray)
        p.command("xray 1")
        p.command("colamp 14 29 0")
        p.set_cvar("opendream.light_look", "1")
        time.sleep(0.3)
        img = settled(p)
        if img is None:
            fails.append(f"{case}: gap: no frame")
        else:
            Image.fromarray(img.astype(np.uint8)).save(WALLS_OUT / "gap_look1.png")
            # The edge at a quarter, half and three quarters of the light: each a straight line, no step
            for name, y0, y1, top in (("upper", 29.2, 30.5, True), ("lower", 27.5, 28.8, False)):
                for level in (0.25, 0.5, 0.75):
                    rms, n, jump = wedge_edge(img, 9.2, 11.3, y0, y1, top, level)
                    line = (f"gap wedge {name} edge at {level:.0%} over x 9.2-11.3: {n} columns, off a straight line "
                            f"{rms:.2f} px rms, largest step {jump} px")
                    lines.append(line)
                    print(f"  {case}: {line}")
                    if n < 20 or rms > EDGE_RMS_MAX or jump > EDGE_STEP_MAX:
                        fails.append(f"{case}: the shadow edge past the gap is not a straight line: {line}")
        p.command("xray 0")
        p.set_cvar("opendream.light_look", "0")
        p.set_cvar("opendream.light_wall_fade", "true")
        p.command("colamp 13 27 0")
        p.command("column 0")
        p.command("lightonly 0")
        verify_end(p, case, fails, lines)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    (WALLS_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails


EDGE_RMS_MAX = 1.0  # px
EDGE_STEP_MAX = 3   # px from one pixel column to the next


def wedge_edge(img, x0, x1, y0, y1, top, level=0.5):
    """The light's edge in host tiles x0-x1, y0-y1 (11-tile view round 14,30): per pixel column the first row from the
    dark side whose level is half the band's brightest; the RMS distance of those rows from the line fitted through
    them (px), and the columns used"""
    h, w = img.shape[:2]
    t = min(w, h) / 11
    c0, c1 = int(w / 2 + (x0 - 14) * t), int(w / 2 + (x1 - 14) * t)
    r0, r1 = int(h / 2 - (y1 - 30) * t), int(h / 2 - (y0 - 30) * t)
    g = img.astype(np.float64).max(axis=2)[r0:r1, c0:c1]
    xs, ys = [], []
    for c in range(g.shape[1]):
        col = g[:, c] if top else g[::-1, c]
        peak = col.max()
        if peak < 30:
            continue
        hit = np.nonzero(col >= peak * level)[0]
        if len(hit):
            xs.append(c)
            ys.append(hit[0])
    if len(xs) < 3:
        return 0.0, len(xs), 0
    a, b = np.polyfit(xs, ys, 1)
    r = np.array(ys) - (a * np.array(xs) + b)
    return float(np.sqrt((r ** 2).mean())), len(xs), int(np.abs(np.diff(ys)).max())


DYN_OUT = Path(__file__).resolve().parent.parent / "out" / "dynlight"
FILMS = Path(r"E:\ToolData\AI-tools\opendream\enginelight\out")


def shadow_edge_line(img, geometry):
    """The carrier at 14,13 above the wall (x 15, y 8-12): east of x 15.5 the light must stop exactly at the line from
    the carrier's centre through the wall's top right corner 15.5,12.5. Counts pixels lit where the exact rule says dark
    or the other way, past 1 px from that line, within 3.4 tiles (bright enough to tell)."""
    t, ox, oy = geometry(img)
    h, w = img.shape[:2]
    c = np.arange(w)
    r = np.arange(h)
    X = 9 - 0.5 + (c + 0.5 - ox) / t
    Y = 21 + 0.5 - (r + 0.5 - oy) / t
    X, Y = np.meshgrid(X, Y)
    ex, ey = 14.0, 13.0
    dx, dy = X - ex, Y - ey
    area = (X > 15.5 + 1.5 / t) & (np.hypot(dx, dy) < 3.4)
    with np.errstate(divide="ignore", invalid="ignore"):
        y_at_15_5 = ey + dy * (1.5 / dx)
        y_at_14_5 = ey + dy * (0.5 / dx)
    dark = (y_at_15_5 <= 12.5) & (y_at_14_5 >= 7.5)
    # Distance from the edge line through (ex, ey) and (15.5, 12.5), in pixels
    lx, ly = 1.5, -0.5
    edge_px = np.abs(dx * ly - dy * lx) / np.hypot(lx, ly) * t
    area &= edge_px > 1.0
    lit = img.astype(np.float64).max(axis=2) > 10
    wrong = area & (lit == dark)
    return (f"shadow edges: off {int(wrong.sum())} of {int(area.sum())} px (lit where dark "
            f"{int((wrong & dark).sum())}, dark where lit {int((wrong & ~dark).sum())}), farthest off the line "
            f"{float(edge_px[wrong].max()) if wrong.any() else 0:.1f} px")


def shadow_shape_line(img, open_img, geometry):
    """The same pose (carrier at 14,13 beside the wall's top) with walls on (img) and off (open_img): every pixel
    whose line to the carrier's centre crosses no wall tile (but its own) has the open light (tg's round profile,
    within 3 of 255); every other one is dark; a wall's pixel has the open light times the bilinear mix of what
    reaches its tile's corners. Pixels within 1.5 px of a change of that rule are left out."""
    t, ox, oy = geometry(img)
    h, w = img.shape[:2]
    X = 9 - 0.5 + (np.arange(w) + 0.5 - ox) / t
    Y = 21 + 0.5 - (np.arange(h) + 0.5 - oy) / t
    X, Y = np.meshgrid(X, Y)
    ex, ey = 14.0, 13.0

    def crosses(px, py, ylo, yhi):
        # Segment (ex, ey) -> (px, py) against the box x 14.5-15.5, y ylo-yhi (Liang-Barsky)
        dx, dy = px - ex, py - ey
        t0, t1 = np.zeros_like(px), np.ones_like(px)
        with np.errstate(divide="ignore", invalid="ignore"):
            for d, lo, hi, s in ((dx, 14.5, 15.5, ex), (dy, ylo, yhi, ey)):
                a = (lo - s) / d
                b = (hi - s) / d
                near, far = np.minimum(a, b), np.maximum(a, b)
                zero = d == 0
                inside = (s >= lo) & (s <= hi)
                near = np.where(zero, np.where(inside, -np.inf, np.inf), near)
                far = np.where(zero, np.where(inside, np.inf, -np.inf), far)
                t0, t1 = np.maximum(t0, near), np.minimum(t1, far)
        return t0 < t1

    def walk_blocked(px, py):
        # Any wall tile (x 15, y 8-12) on the line but the end's own tile
        out = np.zeros(px.shape, bool)
        for k in range(8, 13):
            own = (px >= 14.5) & (px < 15.5) & (py >= k - 0.5) & (py < k + 0.5)
            out |= crosses(px, py, k - 0.5, k + 0.5) & ~own
        return out

    def corner_seen(cx, cy):
        # The line stops just short of the corner, on the light's side
        bx, by = ex - cx, ey - cy
        n = np.hypot(bx, by)
        return 0.0 if walk_blocked(np.array([cx + bx / n * 0.002]), np.array([cy + by / n * 0.002]))[0] else 1.0

    def seen(px, py):
        # 0 to 1; a pixel of a wall: the bilinear mix of what reaches its tile's 4 corners (as the shader's seenIn)
        out = np.where(walk_blocked(px, py), 0.0, 1.0)
        for k in range(8, 13):
            inside = (px >= 14.5) & (px < 15.5) & (py >= k - 0.5) & (py < k + 0.5)
            if not inside.any():
                continue
            sw, se = corner_seen(14.5, k - 0.5), corner_seen(15.5, k - 0.5)
            nw, ne = corner_seen(14.5, k + 0.5), corner_seen(15.5, k + 0.5)
            fx, fy = px - 14.5, py - (k - 0.5)
            mixed = (sw * (1 - fx) + se * fx) * (1 - fy) + (nw * (1 - fx) + ne * fx) * fy
            out = np.where(inside, mixed, out)
        return out

    def blocked(px, py):
        return seen(px, py) < 0.5

    b = blocked(X, Y)
    e = 1.5 / t
    stable = np.ones_like(b)
    for sx, sy in ((e, 0), (-e, 0), (0, e), (0, -e)):
        stable &= blocked(X + sx, Y + sy) == b
    area = stable & (np.hypot(X - ex, Y - ey) < 4.4)
    got = img.astype(np.float64).max(axis=2)
    want = seen(X, Y) * open_img.astype(np.float64).max(axis=2)
    off = area & (np.abs(got - want) > 3)
    shaded = area & b & (open_img.astype(np.float64).max(axis=2) > 10)
    return (f"shadow shape: off {int(off.sum())} of {int(area.sum())} px (shaded by the wall {int(shaded.sum())}, "
            f"lit where it should not be {int((off & b).sum())}, not the open light {int((off & ~b).sum())})")


def run_dynlight(case, golden, odh, Probe, ProbeError):
    """PERF-11 step B, scenes/dynlight: a moving light carried by a mob, the engine (per pixel, od_set_light Dynamic)
    against tg's way (-D OLD: an underlay image of tg's profile and alpha). The viewer stands east of a short wall and
    sees the tiles behind it.
    - walls 0 (passes walls, as tg): the engine frame matches tg's within 6 of 255, under 1% of pixels off by more than 3;
    - walls 1: behind the wall (tiles 16-17, 9-11) the engine is dark (tg: lit through the wall); the shadow's edge is
      the exact line past the wall's corner (shadow_edge_line: no steps);
    - a step east above the wall, filmed: the light's centre moves on in every frame by at most 6 px (no step a tile);
    - beam (cast 3, facing east, then west): the bright side follows the dir."""
    DYN_OUT.mkdir(parents=True, exist_ok=True)
    FILMS.mkdir(parents=True, exist_ok=True)
    fails, lines = [], []
    tile = None

    def region(img, x0, x1, y0, y1):
        box = img[rows(img, y0, y1), cols(img, x0, x1)]
        return float(box.mean())

    def geometry(img):
        # The 15x15 view round the viewer at 16,14
        h, w = img.shape[:2]
        t = min(w, h) / 15
        return t, (w - 15 * t) / 2, (h - 15 * t) / 2

    def rows(img, y0, y1):
        t, ox, oy = geometry(img)
        r0, r1 = 14 + 7 - y1, 14 + 7 - y0
        return slice(int(oy + r0 * t), int(oy + (r1 + 1) * t))

    def cols(img, x0, x1):
        t, ox, oy = geometry(img)
        return slice(int(ox + (x0 - 16 + 7) * t), int(ox + (x1 - 16 + 8) * t))

    def centroid_x(img):
        # The band of rows 16-18 round the carrier's row 17
        g = img[rows(img, 16, 18)].astype(np.float64).mean(axis=2)
        g = np.where(g > 20, g, 0)
        s = g.sum()
        return float((g.sum(axis=0) * np.arange(g.shape[1])).sum() / s) if s else None

    def film(p, n=40):
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(n, n, "go 4")
        return [np.asarray(Image.open(f).convert("RGB")).astype(np.int16) for f in sorted(dump_dir.glob("*.png"))]

    def after(p, command, prev):
        """Run a command, wait for a frame unlike prev, then a settled frame"""
        p.command(command)
        deadline = time.time() + 3
        img = prev
        while time.time() < deadline:
            img = settled(p, 1.0)
            if prev is None or img is None or img.shape != prev.shape or not np.array_equal(img, prev):
                break
        return settled(p)

    shots = {}
    # DYNLIGHT_DEFINES=NOCONE (comma list): extra defines of the engine run, to see a part fail by hand
    extra = [x for d in os.environ.get("DYNLIGHT_DEFINES", "").split(",") if d for x in ("-D", d)]
    for mode, defs in (("old", ["-D", "OLD"]), ("engine", extra)):
        p = Probe("odprobe", timeout=15)
        odh("scene", "dynlight", 520, 540, "--od-only", "--wait", 0, *defs, "--cvar", p.cvar)
        try:
            p.wait_ready()
            p.set_cvar("opendream.engine_lighting", "true")
            time.sleep(0.3)
            first = settled(p)
            if mode == "engine":
                shots["engine_walls"] = first
                shots["engine_edge"] = after(p, "put 14 13", first)
                shots["engine_edge_open"] = after(p, "walls 0", shots["engine_edge"])
                shots["engine_plain"] = after(p, "put 13 10", shots["engine_edge_open"])
            else:
                shots["old_plain"] = first
            # The beam above the wall, at 13,16
            p.command("put 13 16")
            settled(p)
            shots[f"{mode}_beam_east"] = after(p, "beam 1", settled(p))
            shots[f"{mode}_beam_west"] = after(p, "face 8", shots[f"{mode}_beam_east"])
            p.command("beam 0")
            p.command("face 4")
            p.command("put 12 17")
            settled(p)
            frames = film(p)
            xs = [centroid_x(f) for f in frames]
            xs = [x for x in xs if x is not None]
            jumps = [b - a for a, b in zip(xs, xs[1:])]
            line = (f"{mode} glide: {len(frames)} frames, centre x {xs[0]:.1f} -> {xs[-1]:.1f}, largest step "
                    f"{max(jumps, default=0):.1f} px, back steps {sum(1 for j in jumps if j < -0.5)}") if xs else f"{mode} glide: no frames"
            lines.append(line)
            print(f"  {case}: {line}")
            if mode == "engine" and (not xs or max(jumps, default=99) > 6 or xs[-1] - xs[0] < 20):
                fails.append(f"{case}: the engine light does not follow the glide smoothly: {line}")
            for i in (0, len(frames) // 2, len(frames) - 1):
                if frames:
                    Image.fromarray(frames[i].astype(np.uint8)).save(FILMS / f"dynlight_{mode}_glide_{i:02d}.png")
            if mode == "engine":
                # A wall row (19-21, 18), the light under its middle: the three faces lit, the side ones through the
                # corners beside the middle wall
                p.command("walls 1")
                p.command("row")
                img = after(p, "put 20 17", settled(p))
                if img is not None:
                    Image.fromarray(img.astype(np.uint8)).save(FILMS / "dynlight_engine_row.png")
                    faces = [region(img, x, x, 18, 18) for x in (19, 20, 21)]
                    line = "wall row faces (19, 20, 21): " + ", ".join(f"{v:.1f}" for v in faces)
                    lines.append(line)
                    print(f"  {case}: {line}")
                    if min(faces) < 0.5 * faces[1]:
                        fails.append(f"{case}: a wall face beside the one in front of the light is dark: {line}")
        except ProbeError as e:
            fails.append(f"{case}: {mode}: probe: {e}")

    for name, img in shots.items():
        if img is not None:
            Image.fromarray(img.astype(np.uint8)).save(FILMS / f"dynlight_{name}.png")
    a, b = shots.get("old_plain"), shots.get("engine_plain")
    if a is not None and b is not None and a.shape == b.shape:
        d = np.abs(a - b).max(axis=2)
        line = f"walls 0 against tg: max {int(d.max())}, mean {d.mean():.3f}, over 3: {(d > 3).mean() * 100:.3f}%"
        lines.append(line)
        print(f"  {case}: {line}")
        Image.fromarray(np.clip(d * 16, 0, 255).astype(np.uint8)).save(FILMS / "dynlight_diff_walls0.png")
        if d.max() > 6 or (d > 3).mean() > 0.01:
            fails.append(f"{case}: {line}")
    if shots.get("old_plain") is not None and shots.get("engine_walls") is not None:
        old_behind = region(shots["old_plain"], 16, 17, 9, 11)
        new_behind = region(shots["engine_walls"], 16, 17, 9, 11)
        line = f"behind the wall (16-17, 9-11): tg {old_behind:.1f}, engine walls on {new_behind:.1f}"
        lines.append(line)
        print(f"  {case}: {line}")
        if not (old_behind > 15 and new_behind < 2):
            fails.append(f"{case}: {line}")
    if shots.get("engine_edge") is not None:
        line = shadow_edge_line(shots["engine_edge"], geometry)
        lines.append(line)
        print(f"  {case}: {line}")
        if not line.startswith("shadow edges: off 0 "):
            fails.append(f"{case}: the wall's shadow is not where the exact line puts it: {line}")
    if shots.get("engine_edge") is not None and shots.get("engine_edge_open") is not None:
        line = shadow_shape_line(shots["engine_edge"], shots["engine_edge_open"], geometry)
        lines.append(line)
        print(f"  {case}: {line}")
        # A few pixels on a tile's edge: half a pixel between the picture's and the shader's pixel centres
        off, total = (int(v) for v in re.match(r"shadow shape: off (\d+) of (\d+)", line).groups())
        if off > total // 2000 or "shaded by the wall 0," in line:
            fails.append(f"{case}: the lit shape is not the open light cut by the exact shadow: {line}")
    for mode in ("old", "engine"):
        e, w = shots.get(f"{mode}_beam_east"), shots.get(f"{mode}_beam_west")
        if e is None or w is None:
            continue
        # The carrier at 13,16: east of it 15-16, west of it 10-11 (rows 15-17)
        ee, ew = region(e, 15, 16, 15, 17), region(e, 10, 11, 15, 17)
        we, ww = region(w, 15, 16, 15, 17), region(w, 10, 11, 15, 17)
        line = f"{mode} beam facing east: east {ee:.1f} west {ew:.1f}; facing west: east {we:.1f} west {ww:.1f}"
        lines.append(line)
        print(f"  {case}: {line}")
        if mode == "engine" and not (ee > ew + 5 and ww > we + 5):
            fails.append(f"{case}: the beam does not follow the dir: {line}")
    # tg's directional light: the cast light and the cone round the holder (od_light_cone) against tg's images
    for facing in ("east", "west"):
        a, b = shots.get(f"old_beam_{facing}"), shots.get(f"engine_beam_{facing}")
        if a is None or b is None or a.shape != b.shape:
            continue
        d = np.abs(a - b).max(axis=2)
        Image.fromarray(np.clip(d * 16, 0, 255).astype(np.uint8)).save(FILMS / f"dynlight_diff_cone_{facing}.png")
        line = f"cone facing {facing} against tg: max {int(d.max())}, mean {d.mean():.3f}, over 3: {(d > 3).mean() * 100:.3f}%"
        lines.append(line)
        print(f"  {case}: {line}")
        if d.max() > 6 or (d > 3).mean() > 0.01:
            fails.append(f"{case}: {line}")
    (DYN_OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails
