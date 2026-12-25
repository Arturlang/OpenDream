"""Client cases losshape, loswindows, losround, losslivers: the shape of the Line of sight shading against the walls
(scenes/sightwalls -D DELTA, a corridor of /tg/ DeltaStation by arrivals).

A frame divided by the same one with x-ray is the shading alone, whatever the light. What should be seen is worked out
from the map here, by straight lines from the middle of the eye's tile."""
import re
import time
from pathlib import Path

import numpy as np
from PIL import Image

from still import still

OUT = Path(__file__).resolve().parent.parent / "out" / "sightshape"
SCENE = Path(__file__).resolve().parent.parent / "scenes" / "sightwalls" / "scene.dm"
VIEW = 15
SEE_TURFS = 16
STEP = 2       # pixels between the points that are looked at
WINDOWS = [(10, y) for y in (6, 7, 8)] + [(x, 14) for x in (12, 13, 14)]


def tiles():
    text = SCENE.read_text("utf-8")
    rows = re.findall(r'"([^"]{25})"', text[text.index("#ifdef DELTA"):text.index("#else")])
    return {(x + 1, len(rows) - j): c for j, row in enumerate(rows) for x, c in enumerate(row)}


MAP = tiles()
WALLS = [t for t, c in MAP.items() if c in "#O"]


def reach(eye, xs, ys):
    """Whether a straight line from the eye gets to each point (arrays in tiles, tile t centred on t)"""
    return seen_from(eye[0], eye[1], xs, ys)


def seen_from(ex, ey, xs, ys):
    clear = np.ones(xs.shape, bool)
    dx, dy = xs - ex, ys - ey
    for wx, wy in WALLS:
        t0, t1 = np.zeros(xs.shape), np.ones(xs.shape)
        for d, p, w in ((dx, ex, wx), (dy, ey, wy)):
            with np.errstate(divide="ignore", invalid="ignore"):
                a, b = (w - 0.5 - p) / d, (w + 0.5 - p) / d
            t0, t1 = np.maximum(t0, np.fmin(a, b)), np.minimum(t1, np.fmax(a, b))
        clear &= ~(t1 - t0 > 1e-6)
    return clear


class Shade:
    """The shading at a grid of points: value (0 hidden, 1 seen, nan where there's no light), places, tile kinds"""

    def __init__(self, img, plain, eye):
        h, w = img.shape[:2]
        t = min(w, h) / VIEW
        rows, cols = np.mgrid[STEP:h - STEP:STEP, STEP:w - STEP:STEP]
        self.xs, self.ys = eye[0] + (cols - w / 2) / t, eye[1] - (rows - h / 2) / t
        base = plain[rows, cols].max(axis=2).astype(float)
        self.v = np.where(base > 60, img[rows, cols].max(axis=2) / np.maximum(base, 1), np.nan)
        self.tx, self.ty = np.floor(self.xs + 0.5).astype(int), np.floor(self.ys + 0.5).astype(int)
        inner = (np.abs(self.xs - self.tx) < 0.47) & (np.abs(self.ys - self.ty) < 0.47)
        kinds = np.vectorize(lambda x, y: MAP.get((x, y), " "))(self.tx, self.ty)
        self.wall = np.isin(kinds, ["#", "O"]) & inner
        self.floor = np.isin(kinds, [".", "*"]) & inner
        self.eye = eye

    def tile(self, t):
        v = self.v[(self.tx == t[0]) & (self.ty == t[1]) & (np.abs(self.xs - t[0]) < 0.47) & (np.abs(self.ys - t[1]) < 0.47)]
        return v[~np.isnan(v)]


def settled(p, name=None):
    time.sleep(0.25)
    img = still(p, 0.12)
    if img is not None and name:
        Image.fromarray(img.astype(np.uint8)).save(OUT / f"{name}.png")
    return img


def start(odh, Probe):
    OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=12)
    odh("scene", "sightwalls", 720, 720, "--od-only", "--wait", 0, "-D", "DELTA", "--cvar", p.cvar)
    p.wait_ready()
    p.command("lightonly 1")
    return p


def shades(p, eye, name, modes):
    """The shading in each (engine lighting, feathering) mode; None with no frame"""
    p.command(f"goto_xy {eye[0]} {eye[1]}")
    found = {}
    for light, feather in modes:
        p.set_cvar("opendream.engine_lighting", "true" if light else "false")
        p.set_cvar("opendream.light_feather_on", "true" if feather else "false")
        p.command(f"sightflags {SEE_TURFS}")
        plain = settled(p)
        p.command("sightflags 0")
        img = settled(p, f"{name}_{eye[0]}_{eye[1]}_light{light}_feather{feather}")
        if plain is None or img is None:
            return None
        found[light, feather] = Shade(img, plain, eye)
    return found


ALL_MODES = ((0, 0), (0, 1), (1, 0), (1, 1))


def run_losshape(case, golden, odh, Probe, ProbeError):
    """One shape in every mode: walls that are seen aren't darkened, what's behind them isn't lit, and engine lighting or
    feathering doesn't move the edge (before: feathering blurred the shading, light went round walls into the dark and
    dark into the walls)."""
    fails = []
    try:
        p = start(odh, Probe)
        for eye in ((9, 12), (8, 7)):
            found = shades(p, eye, case, ALL_MODES)
            if found is None:
                return [f"{case}: no frame at {eye}"]
            first = found[0, 0]
            # Floor that no line from a tile wide eye gets to, right up to the walls
            hidden = first.floor.copy()
            for ox in (-0.92, -0.62, -0.3, 0, 0.3, 0.62, 0.92):
                for oy in (-0.92, -0.62, -0.3, 0, 0.3, 0.62, 0.92):
                    if (round(eye[0] + ox), round(eye[1] + oy)) not in WALLS:
                        hidden &= ~reach((eye[0] + ox, eye[1] + oy), first.xs, first.ys)
            # Walls beside floor that's all in sight
            seen = [t for t in WALLS if abs(t[0] - eye[0]) < 7 and abs(t[1] - eye[1]) < 7 and len(first.tile(t)) and first.tile(t).mean() > 0.9]
            for (light, feather), s in found.items():
                lit = np.where(hidden & (s.v > 0.06))
                deep = 0.0
                for i, j in zip(*lit):
                    d = [max(abs(s.xs[i, j] - x), abs(s.ys[i, j] - y)) - 0.5 for x, y in WALLS]
                    deep = max(deep, min(d))
                dark = [t for t in seen if len(s.tile(t)) and s.tile(t).min() < 0.93]
                print(f"  {case}: eye {eye} light {light} feather {feather}: {len(lit[0])} of {hidden.sum()} hidden points lit "
                      f"(brightest {np.nanmax(np.where(hidden, s.v, 0)):.2f}, {deep:.2f} tiles from a wall); {len(dark)} of {len(seen)} walls shaded")
                if len(lit[0]) > 2:
                    fails.append(f"{case}: eye {eye} light {light} feather {feather}: {len(lit[0])} points behind walls show")
                if dark:
                    fails.append(f"{case}: eye {eye} light {light} feather {feather}: seen walls are darkened: {dark[:6]}")
                both = ~np.isnan(first.v) & ~np.isnan(s.v)
                moved = both & (np.abs(first.v - s.v) > (0.6 if feather else 0.08))
                if moved.sum() > (100 if feather else 5):
                    fails.append(f"{case}: eye {eye} light {light} feather {feather}: another shape than with both off ({moved.sum()} points)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_loswindows(case, golden, odh, Probe, ProbeError):
    """Windows between walls are shown whole like the walls (before: the shadow of the wall beside them cut a black
    triangle into them, and past it a bright one ran along the row)"""
    fails = []
    try:
        p = start(odh, Probe)
        for eye, want in (((9, 12), WINDOWS), ((8, 11), WINDOWS), ((8, 7), WINDOWS[:3])):
            found = shades(p, eye, case, ((0, 0), (1, 1)))
            if found is None:
                return [f"{case}: no frame at {eye}"]
            for mode, s in found.items():
                worst = {t: float(s.tile(t).min()) for t in want if len(s.tile(t))}
                cut = {t: round(v, 2) for t, v in worst.items() if v < 0.95}
                print(f"  {case}: eye {eye} mode {mode}: {len(worst)} windows, darkest point {min(worst.values()):.2f}")
                if cut or len(worst) < 3:
                    fails.append(f"{case}: eye {eye} mode {mode}: windows cut by the shading: {cut} of {len(worst)}")

        # The light alone: the lamp at 9,10 shines past the wall at 10,9 onto the windows below it
        for cvar, value in (("engine_lighting", "true"), ("light_look", "1"), ("light_feather_on", "false")):
            p.set_cvar("opendream." + cvar, value)
        p.command(f"sightflags {SEE_TURFS}")
        img = settled(p, f"{case}_cast")
        if img is None:
            return [f"{case}: no frame of the light"]
        h, w = img.shape[:2]
        t = min(w, h) / VIEW
        light = img.max(axis=2).astype(int)
        for x, y in WINDOWS[:3]:
            cx, cy = w / 2 + (x - 8) * t, h / 2 - (y - 7) * t
            part = light[int(cy - 0.45 * t):int(cy + 0.45 * t), int(cx - 0.45 * t):int(cx + 0.45 * t)]
            step = max(int(np.abs(np.diff(part, axis=0)).max()), int(np.abs(np.diff(part, axis=1)).max()))
            print(f"  {case}: cast shadows: window {x},{y} light {part.min()} to {part.max()}, steepest step {step}")
            if step > 12:
                fails.append(f"{case}: a cast shadow cuts the window at {x},{y} (a step of {step} between two pixels)")
        p.command("sightflags 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_losround(case, golden, odh, Probe, ProbeError):
    """Next to a wall one sees round its corner, with a smooth edge (before: whole tiles, squares in the dark), and what
    BYOND shows within 2 tiles is at least partly there"""
    from fov_cases import whole_tile_cuts
    fails = []
    try:
        p = start(odh, Probe)
        kinds = {t: "wall" if c in "#OWDL" else "floor" for t, c in MAP.items()}
        for eye in ((9, 13), (7, 13), (10, 15), (9, 17)):
            p.command(f"goto_xy {eye[0]} {eye[1]}")
            p.command("rays 0")
            time.sleep(0.3)
            settled(p)
            rows = p.tiles()["rows"]
            er = next(i for i, r in enumerate(rows) if "@" in r)
            ec = rows[er].index("@")
            byond = {(c - ec, er - r) for r, row in enumerate(rows) for c, ch in enumerate(row)
                     if ch == "." and max(abs(c - ec), abs(er - r)) <= 2}
            p.command("rays 1")
            found = shades(p, eye, case, ((0, 0),))
            if found is None:
                return [f"{case}: no frame at {eye}"]
            s = found[0, 0]
            img = np.asarray(Image.open(OUT / f"{case}_{eye[0]}_{eye[1]}_light0_feather0.png").convert("RGB"))
            near = {(x - eye[0], y - eye[1]): k for (x, y), k in kinds.items() if abs(x - eye[0]) <= 4 and abs(y - eye[1]) <= 4}
            cuts = whole_tile_cuts(img, min(img.shape[:2]) / VIEW, near, 4)
            shown = {d: float(s.tile((eye[0] + d[0], eye[1] + d[1])).mean()) for d in byond if len(s.tile((eye[0] + d[0], eye[1] + d[1])))}
            least = {d: round(v, 2) for d, v in shown.items() if v < 0.99}
            print(f"  {case}: eye {eye}: whole tile edges {cuts}; BYOND shows {len(shown)} floor tiles within 2, not all of these: {least}")
            if cuts:
                fails.append(f"{case}: eye {eye}: whole tiles are cut out of the dark: {cuts}")
            if any(v < 0.25 for v in shown.values()):
                fails.append(f"{case}: eye {eye}: tiles next to the eye that BYOND shows are dark: {least}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def slivers(eye, s):
    """Floor points further than 5 tiles that only a bit in the middle of the eye's line sees (engine_fov.swsl, 0.6 tiles
    each way), under a fifth of it"""
    points = s.floor & ~np.isnan(s.v) & (np.hypot(s.xs - eye[0], s.ys - eye[1]) > 5)
    xs, ys = s.xs[points], s.ys[points]
    dx, dy = xs - eye[0], ys - eye[1]
    n = np.hypot(dx, dy)
    line = np.linspace(-0.6, 0.6, 31)
    clear = np.array([seen_from(eye[0] - dy / n * t, eye[1] + dx / n * t, xs, ys) for t in line])
    share = clear.mean(axis=0)
    thin = np.zeros(points.shape, bool)
    thin[points] = (share > 0.06) & (share < 0.2) & ~clear[0] & ~clear[-1]
    return thin


def run_losslivers(case, golden, odh, Probe, ProbeError):
    """A sliver of floor seen between two corners fades in with its width, so it's no thin bright line; wide parts stay as
    they are. Turned off with opendream.sight_thin_fade 0."""
    fails = []
    try:
        p = start(odh, Probe)
        total = 0
        for eye in ((8, 12), (13, 16)):
            got = {}
            for fade in ("0", "0.25"):
                try:
                    p.set_cvar("opendream.sight_thin_fade", fade)
                except ProbeError:
                    pass  # Not there before the fade
                found = shades(p, eye, f"{case}_{fade}", ((0, 0),))
                if found is None:
                    return [f"{case}: no frame at {eye}"]
                got[fade] = found[0, 0]
            thin = slivers(eye, got["0"])
            total += thin.sum()
            a, b = (float(got[f].v[thin].max()) if thin.any() else 0.0 for f in ("0", "0.25"))
            both = got["0"].floor & (got["0"].v > 0.95)
            lost = float((got["0.25"].v[both] < 0.7).mean())
            print(f"  {case}: eye {eye}: {thin.sum()} points in slivers, brightest {a:.2f} with the fade off, {b:.2f} with it; "
                  f"{lost:.1%} of the bright floor went dark")
            if b > 0.15 or (thin.any() and a < b + 0.1):
                fails.append(f"{case}: eye {eye}: a sliver is {b:.2f} bright ({a:.2f} with the fade off)")
            if lost > 0.01:
                fails.append(f"{case}: eye {eye}: the fade hides {lost:.1%} of what is seen")
        if total < 10:
            fails.append(f"{case}: only {total} points in slivers")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_losedge(case, golden, odh, Probe, ProbeError):
    """Things on tiles just past the ones sight looks at, that hang over one of those: the kept list has them as soon as
    the tile they hang over is seen, as a list made from nothing does"""
    fails = []
    try:
        p = start(odh, Probe)
        p.command("rails")
        p.command("goto_xy 9 13")
        settled(p)
        p.set_cvar("opendream.kept_list_verify", "true")
        p.send("keptlist", "reset")
        for way in (2, 2, 8, 1, 1, 4, 2, 2, 1, 1):
            p.command(f"stepglide {way} 4")
            time.sleep(0.5)
        kept = p.send("keptlist")
        print(f"  {case}: {kept['verified']} frames compared, {kept['differ']} differ {kept['last']}")
        if kept["verified"] < 50 or kept["differ"]:
            fails.append(f"{case}: the kept list differs in {kept['differ']} of {kept['verified']} frames: {kept['last']}")
        p.set_cvar("opendream.kept_list_verify", "false")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
