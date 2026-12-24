"""Client cases losblack, loshides, lospops: with Line of sight on, its shading alone decides what is hidden, on the
eye's level and on the level seen through open space (scenes/sightlevels).

The x-ray frame has everything drawn and no shading. What the shading should do to it is worked out here from the
walls (reach, as engine_fov.swsl: 9 eye points in a square 0.3 tiles apart)."""
import time
from pathlib import Path

import numpy as np
from PIL import Image

from still import still

OUT = Path(__file__).resolve().parent.parent / "out" / "sightlevels"
VIEW = 15
SPREAD = 0.3
WALLS = [(12, y) for y in range(1, 22) if y != 10]
STEP = 4  # pixels between the points that are looked at
NORTH, SOUTH = 1, 2


def reach(eye, xs, ys):
    """Share of the 9 eye points whose line gets to each point (arrays in tiles, tile t centred on t)"""
    total = np.zeros(xs.shape)
    for ox in (-SPREAD, 0, SPREAD):
        for oy in (-SPREAD, 0, SPREAD):
            ax, ay = eye[0] + ox, eye[1] + oy
            clear = np.ones(xs.shape, bool)
            dx, dy = xs - ax, ys - ay
            for wx, wy in WALLS:
                t0, t1 = np.zeros(xs.shape), np.ones(xs.shape)
                for d, p, w in ((dx, ax, wx), (dy, ay, wy)):
                    with np.errstate(divide="ignore", invalid="ignore"):
                        a, b = (w - 0.5 - p) / d, (w + 0.5 - p) / d
                    t0 = np.maximum(t0, np.fmin(a, b))
                    t1 = np.minimum(t1, np.fmax(a, b))
                clear &= ~(t1 - t0 > 1e-6)
            total += clear
    return total / 9


def points(img, eye):
    """Pixel rows and columns of the points west of the wall column, and their places in tiles"""
    h, w = img.shape[:2]
    t = min(w, h) / VIEW
    rows, cols = np.mgrid[STEP:h - STEP:STEP, STEP:w - STEP:STEP]
    xs, ys = eye[0] + (cols - w / 2) / t, eye[1] - (rows - h / 2) / t
    keep = (xs > max(3, eye[0] - 7.2)) & (xs < 11) & (ys > 3.6) & (ys < 18.4)
    return rows[keep], cols[keep], xs[keep], ys[keep]


def sure(eye, xs, ys, margin):
    """Points that are seen, and that are hidden, with everything within margin tiles of them"""
    seen, hidden = np.ones(xs.shape, bool), np.ones(xs.shape, bool)
    for ox in (-margin, 0, margin):
        for oy in (-margin, 0, margin):
            r = reach(eye, xs + ox, ys + oy)
            seen &= r > 0.999
            hidden &= r < 0.001
    return seen, hidden


def shot(p, name, *commands):
    for c in commands:
        p.command(c)
    time.sleep(0.3)
    img = still(p, 0.15, 6)
    if img is not None:
        OUT.mkdir(parents=True, exist_ok=True)
        Image.fromarray(img.astype(np.uint8)).save(OUT / f"{name}.png")
    return img


def start(odh, Probe, scene):
    p = Probe("odprobe", timeout=12)
    odh("scene", scene, 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    p.set_cvar("opendream.engine_lighting", "false")
    return p


def run_losblack(case, golden, odh, Probe, ProbeError):
    """No black tile: with Dim hidden map on, a hidden place shows its floor dim on every level (before: nothing on
    open space). What's seen looks as it does with x-ray."""
    fails = []
    try:
        p = start(odh, Probe, "sightlevels")
        p.set_cvar("opendream.sight_hidden_on", "true")
        p.set_cvar("opendream.sight_hidden_show", 0.15)
        p.command("show 0 0 0 0")
        # The planes the shading covers are known a frame late: what was kept before has to be made again
        for c in ("relay_light 0", "place 9 12", "place 14 11", "relay_light 1"):
            p.command(c)
            time.sleep(0.4)
        kept = shot(p, "black_kept")
        for eye in ((14, 11), (14, 10), (15, 11)):
            name = f"black_{eye[0]}_{eye[1]}"
            full, img = shot(p, name + "_xray", f"place {eye[0]} {eye[1]}", "xray 1"), shot(p, name, "xray 0")
            if full is None or img is None:
                return [f"{case}: no frame at {eye}"]
            rows, cols, xs, ys = points(img, eye)
            seen, _ = sure(eye, xs, ys, 0.25)
            _, hidden = sure(eye, xs, ys, 0.5)
            a, b = full[rows, cols].astype(float), img[rows, cols].astype(float)
            share = b.sum(axis=1) / np.maximum(a.sum(axis=1), 1)
            near = np.maximum(abs(xs - eye[0]), abs(ys - eye[1])) < 3  # whole tiles by BYOND's rule beside the eye
            hidden &= ~near
            black = float((share[hidden] < 0.12).mean()) if hidden.any() else 1
            off = float((np.abs(share[seen] - 1) > 0.05).mean()) if seen.any() else 0
            print(f"  {case}: eye {eye}: {hidden.sum()} hidden points, {black:.0%} black; {seen.sum()} seen points, {off:.0%} not as with x-ray")
            if black > 0.01:
                fails.append(f"{case}: eye {eye}: {black:.0%} of the hidden places are black, not dim")
            if off > 0.01:
                fails.append(f"{case}: eye {eye}: {off:.0%} of the seen places aren't drawn in full")
            bright = float((share[hidden] > 0.4).mean()) if hidden.any() else 1
            if bright > 0.01:
                fails.append(f"{case}: eye {eye}: {bright:.0%} of the hidden places are brighter than dim")
            if kept is not None:
                stale = int((np.abs(kept - img).max(axis=2) > 6).sum())
                kept = None
                if stale:
                    fails.append(f"{case}: {stale} px still as before the light's relay came back")
            green = int(((img[:, :, 1] > img[:, :, 0] + 12) & (img[:, :, 1] > img[:, :, 2] + 12)).sum())
            if green:
                fails.append(f"{case}: eye {eye}: the man behind the wall shows ({green} px)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_loshides(case, golden, odh, Probe, ProbeError):
    """A wall hides what's behind it on every level, also what is drawn over the light (before: a glow on a tile that's
    partly seen showed whole)"""
    fails = []
    try:
        p = start(odh, Probe, "sightlevels")
        p.set_cvar("opendream.sight_hidden_on", "false")
        p.command("show 1 1 1 1")
        for eye in ((14, 11), (14, 10), (15, 11)):
            name = f"hides_{eye[0]}_{eye[1]}"
            img = shot(p, name, f"place {eye[0]} {eye[1]}", "xray 0")
            if img is None:
                return [f"{case}: no frame at {eye}"]
            rows, cols, xs, ys = points(img, eye)
            _, hidden = sure(eye, xs, ys, 0.5)
            hidden &= np.maximum(abs(xs - eye[0]), abs(ys - eye[1])) >= 3
            lit = img[rows, cols].max(axis=1)
            shows = float((lit[hidden] > 8).mean())
            print(f"  {case}: eye {eye}: {hidden.sum()} hidden points, {shows:.1%} show something (brightest {lit[hidden].max()})")
            if shows > 0.002:
                fails.append(f"{case}: eye {eye}: {shows:.1%} of what's behind the wall shows")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


# Marker: its size in map pixels, its colour, how much of it may come or go from one frame to the next, and where the
# walk past it starts. The near one is 2 tiles from the eye, where BYOND's rule shows whole tiles past a corner.
MARKS = {"pink": (4096, (230, 0, 230), 0.1, "14 13"), "cyan": (4096, (0, 220, 220), 0.1, "14 13"),
         "glow": (1024, (240, 240, 0), 0.25, "14 13"), "near": (1024, (240, 240, 0), 0.25, "13 14")}


def marker_light(img, color):
    """How much light of the marker's colour there is, in pixels at its full brightness"""
    on, off = [c for c in range(3) if color[c]], [c for c in range(3) if not color[c]][0]
    lit = img[:, :, on].min(axis=2)
    ok = (lit > 12) & (img[:, :, off] * 4 < lit) & (img[:, :, on].max(axis=2) - lit <= lit * 0.15 + 2)
    return float(lit[ok].sum()) / max(color)


def run_lospops(case, golden, odh, Probe, ProbeError):
    """A walk past the gap: things on both levels come into sight and leave with the edge of the shading, which moves a
    few pixels a frame. None may appear or vanish at once (before: with the visibility of the one tile it's on)."""
    fails = []
    try:
        p = start(odh, Probe, "sightlevels")
        p.set_cvar("opendream.sight_hidden_on", "false")
        for i, mark in enumerate(MARKS):
            full, color, limit, place = MARKS[mark]
            p.command("show " + " ".join("1" if i == j else "0" for j in range(4)))
            p.command(f"place {place}")
            still(p, 0.1, 3)
            p.command(f"stepglide {SOUTH} 2")  # The first step after a jump has no glide
            still(p, 0.2, 4)
            sizes, jumps = [], []
            for _ in range(4):
                walk = []
                p.framedump(120, 120, f"stepglide {SOUTH} 2")
                kept = {f.stem.split("_")[0]: f for f in (p.dir / "framedump").glob("*.png")}
                for key in sorted(kept):
                    img = np.asarray(Image.open(kept[key]).convert("RGB")).astype(np.int16)
                    walk.append(marker_light(img, color) / (full * (min(img.shape[:2]) / VIEW / 32) ** 2))
                sizes += walk
                jumps += list(np.abs(np.diff(walk)))
            jumps = np.array(jumps)
            pops = int((jumps > limit).sum())
            print(f"  {case}: {mark}: {len(sizes)} frames, shown {min(sizes):.0%} to {max(sizes):.0%}, biggest change {jumps.max():.0%}, {pops} pops")
            if max(sizes) < 0.5:
                fails.append(f"{case}: {mark}: never comes into sight ({max(sizes):.0%})")
            if pops:
                fails.append(f"{case}: {mark}: appears or vanishes at once {pops} times (up to {jumps.max():.0%} of it in a frame)")

        # The kept list and the held frames, each compared to what they stand for, on a walk with everything there
        for cvar in ("kept_list_verify", "hold_verify"):
            p.set_cvar("opendream." + cvar, "true")
        p.set_cvar("opendream.sight_hidden_on", "true")
        p.command("show 1 1 1 1")
        p.command("place 14 13")
        p.send("keptlist", "reset")
        for i in range(8):
            p.command(f"stepglide {SOUTH if i < 4 else NORTH} 4")
            time.sleep(0.6)
        kept, held = p.send("keptlist"), p.send("holdwalk")
        print(f"  {case}: kept list {kept['verified']} frames compared, {kept['differ']} differ; held {held['verified']}, {held['differ']} differ")
        if kept["verified"] < 50 or kept["differ"]:
            fails.append(f"{case}: the kept list differs in {kept['differ']} of {kept['verified']} frames: {kept['last']}")
        if held["differ"]:
            fails.append(f"{case}: a held frame differs {held['differ']} times: {held['last']}")
        for cvar in ("kept_list_verify", "hold_verify"):
            p.set_cvar("opendream." + cvar, "false")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
