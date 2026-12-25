"""Client case of the smooth rotations option (MISC-50, client cvar opendream.smooth_rotate, menu opendream_smoothrotate).

smoothrot: scenes/smoothrot, 3 screen pixels for each map pixel. Frame dumps with the option off and on. For each
    turned 16x16 white square on black: the ideal cover of each screen pixel (the square turned about its centroid,
    4x4 samples a pixel), and from it
      steps: pixels more than half off the ideal (a stair-step of the edge shows as a run of these),
      band:  pixels between 0.1 and 0.9 for each screen pixel of the outline (width of the edge blend in pixels).
    The ship (3x2 white tiles at 30 degrees): seam pixels (inside the hull by 2 px or more, not white) and its outline
    (steps and band as for the squares). On board (the host turns, grey tile-filling objs on it): no dark line
    pixels between host tiles.
    Option on: untransformed squares as with the option off; outline and blur as with it off.
Numbers of each run: out/smoothrot/metrics.txt; pictures out/smoothrot/{off,on}_{sprites,ship}.png.
"""
import math, time
from pathlib import Path

import numpy as np
from PIL import Image

OUT = Path(__file__).resolve().parent.parent / "out" / "smoothrot"
CVAR = "opendream.smooth_rotate"
ICON_PAGE_MB = 4  # turned icons share a page of 1024x1024, made once
MAX_SCALE = 2  # opendream.smooth_rotate_max_scale default (MISC-54)
SCALE = 3.0  # screen pixels for each map pixel (view 288x224 in an 864x672 client area); set from each picture
X0 = Y0 = 0.0  # the view's corner in the picture
ANGLES = (0, 17, 30, 45)
# Map tile -> screen: eye 12,12 in a 9x7 view
VIEW_LEFT, VIEW_TOP = 8, 15


def geometry(img):
    global SCALE, X0, Y0
    h, w = img.shape[:2]
    SCALE = min(w / 288, h / 224)
    X0, Y0 = (w - 288 * SCALE) / 2, (h - 224 * SCALE) / 2


def tile_centre(x, y):
    return X0 + ((x - VIEW_LEFT) * 32 + 16) * SCALE, Y0 + ((VIEW_TOP - y) * 32 + 16) * SCALE


def load(path):
    img = np.asarray(Image.open(path).convert("RGB"), dtype=np.float32) / 255.0
    geometry(img)
    return img


def dump(p, frames=4):
    p.framedump(frames, frames)
    files = sorted((p.dir / "framedump").glob("*.png"))
    return files[-1] if files else None


def wait_dump(p, ready, timeout=6.0):
    """Frame dumps until ready(image) (all looks and the option's redraw are in), or the timeout: the last one"""
    end, img, path = time.time() + timeout, None, None
    while time.time() < end:
        path = dump(p)
        if path is not None:
            img = load(path)
            if ready(img):
                break
        time.sleep(0.1)
    return img, path


def box(img, cx, cy, r):
    h, w = img.shape[:2]
    x0, y0, x1, y1 = max(0, int(cx - r)), max(0, int(cy - r)), min(w, int(cx + r)), min(h, int(cy + r))
    return img[y0:y1, x0:x1], x0, y0


def ideal_rect(shape, x0, y0, cx, cy, hw, hh, angle, samples=4):
    """Cover of each pixel by a rect of half sizes hw, hh, turned by angle (degrees) about cx, cy (screen pixels)"""
    h, w = shape
    o = (np.arange(samples) + 0.5) / samples
    ys, xs = np.mgrid[0:h, 0:w].astype(np.float32)
    c, s = math.cos(math.radians(angle)), math.sin(math.radians(angle))
    cover = np.zeros((h, w), np.float32)
    for oy in o:
        for ox in o:
            dx, dy = xs + x0 + ox - cx, ys + y0 + oy - cy
            u, v = dx * c + dy * s, -dx * s + dy * c
            cover += (np.abs(u) < hw) & (np.abs(v) < hh)
    return cover / (samples * samples)


def edge_metrics(img, cx, cy, r, hw, hh, angle):
    """steps, band, max error for a white rect on black in the box about cx, cy"""
    part, x0, y0 = box(img, cx, cy, r)
    v = part.mean(axis=2)
    total = v.sum()
    if total < 1:
        return None
    ys, xs = np.mgrid[0:v.shape[0], 0:v.shape[1]]
    mx, my = (v * (xs + 0.5)).sum() / total + x0, (v * (ys + 0.5)).sum() / total + y0
    best = None
    for a in {angle, -angle}:
        err = v - ideal_rect(v.shape, x0, y0, mx, my, hw, hh, a)
        got = (int((np.abs(err) > 0.5).sum()), float(np.abs(err).max()))
        if best is None or got[0] < best[0]:
            best = got
    band = float(((v > 0.1) & (v < 0.9)).sum()) / (4 * (hw + hh))
    return {"steps": best[0], "band": round(band, 2), "maxerr": round(best[1], 2), "centre": (round(mx, 1), round(my, 1))}


def seam_metrics(img, angle, hw, hh, inset=2):
    """The ship: pixels inside the hull by inset px or more that are not white, and the hull's edge metrics"""
    v = img.mean(axis=2)
    total = v.sum()
    ys, xs = np.mgrid[0:v.shape[0], 0:v.shape[1]]
    mx, my = (v * (xs + 0.5)).sum() / total, (v * (ys + 0.5)).sum() / total
    best = None
    for a in {angle, -angle}:
        c, s = math.cos(math.radians(a)), math.sin(math.radians(a))
        dx, dy = xs + 0.5 - mx, ys + 0.5 - my
        u, w = dx * c + dy * s, -dx * s + dy * c
        inside = (np.abs(u) < hw - inset) & (np.abs(w) < hh - inset)
        seams = int((inside & (v < 0.9)).sum())
        if best is None or seams < best[0]:
            best = (seams, a)
    edges = edge_metrics(img, mx, my, max(hw, hh) * 1.5, hw, hh, best[1])
    return {"seams": best[0], **(edges or {})}


def line_seams(img, d=3):
    """On board (scene verb board): pixels darker than the grey host tiles with grey 3 px away on both sides (a thin
    dark line between tiles)"""
    v = img.mean(axis=2)
    grey = (v > 0.47) & (v < 0.53)
    dark = v < 0.45
    h = np.zeros_like(dark)
    h[:, d:-d] = dark[:, d:-d] & grey[:, :-2 * d] & grey[:, 2 * d:]
    w = np.zeros_like(dark)
    w[d:-d, :] = dark[d:-d, :] & grey[:-2 * d, :] & grey[2 * d:, :]
    return int((h | w).sum())


def board_ready(img):
    v = img.mean(axis=2)
    return ((v > 0.47) & (v < 0.53)).mean() > 0.3


def sprite_metrics(img):
    m = {}
    for row, ps in ((14, "p"), (12, "")):
        for i, a in enumerate(ANGLES):
            cx, cy = tile_centre(9 + 2 * i, row)
            m[f"sq{a}{ps}"] = edge_metrics(img, cx, cy, 20 * SCALE, 8 * SCALE, 8 * SCALE, a)
    cx, cy = tile_centre(12, 10)
    m["sq2x30p"] = edge_metrics(img, cx, cy, 36 * SCALE, 16 * SCALE, 16 * SCALE, 30)
    return m


def outline_width(img):
    """Green outline of the square at 9,10: its width in screen pixels on the row through the centre"""
    cx, cy = tile_centre(9, 10)
    row = img[int(cy), int(cx - 16 * SCALE):int(cx)]
    green = (row[:, 1] > 0.5) & (row[:, 0] < 0.5)
    return int(green.sum())


def blur_band(img):
    """Blurred square at 15,10: pixels between 0.05 and 0.95 on the row through the centre"""
    cx, cy = tile_centre(15, 10)
    row = img[int(cy), int(cx - 16 * SCALE):int(cx + 16 * SCALE)].mean(axis=1)
    return int(((row > 0.05) & (row < 0.95)).sum())


def sprites_ready(img):
    cx, cy = tile_centre(9, 14)
    sx, sy = tile_centre(15, 10)
    return img[int(cy), int(cx)].mean() > 0.9 and img[int(sy), int(sx)].mean() > 0.3


def ship_ready(img):
    return img[img.shape[0] // 2, img.shape[1] // 2].mean() > 0.9


def run_smoothrot(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    # Outer size: the client area is 864x672 (3 screen pixels a map pixel) with this machine's window frame
    odh("scene", "smoothrot", 880, 711, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, lines = [], []
    OUT.mkdir(parents=True, exist_ok=True)
    shots = {}

    def take(name, ready):
        img, path = wait_dump(p, ready)
        # On board: the camera's crossing ease (SHUTTLE-12) turns the host through other angles for 0.3 s, and a host
        # turned off 30 degrees shows seams with the option off at any time; the shot is of the pose after it
        if name.endswith("_board"):
            end = time.time() + 3
            while p.send("status").get("camera_easing") and time.time() < end:
                time.sleep(0.05)
            img, path = wait_dump(p, ready)
        if path is not None:
            (OUT / f"{name}.png").write_bytes(Path(path).read_bytes())
        if img is None or not ready(img):
            fails.append(f"{case}: {name}: scene not drawn")
        shots[name] = img
        return img

    def set_option(on):
        try:
            p.set_cvar(CVAR, "true" if on else "false")
            return True
        except ProbeError as e:
            fails.append(f"{case}: cvar {CVAR}: {e}")
            return False

    def perf():
        i = p.send("perf")
        return {k: i.get(k) for k in ("viewport_scale", "map_scale", "scaled_planes", "render_targets", "texture_mb")}

    def wait_perf(check, timeout=5.0):
        """perf until check(it) (the 2 s hold after a turned sprite ends), or the last one"""
        end, got = time.time() + timeout, None
        while time.time() < end:
            got = perf()
            if check(got):
                break
            time.sleep(0.1)
        return got

    try:
        p.wait_ready()
        # MISC-54 cost: nothing turned in view (toplain): the option on draws as off, no plane image at scale
        p.set_cvar("opendream.perf_display", "2")
        p.command("toplain")
        set_option(False)
        cost_off = wait_perf(lambda i: i["map_scale"] == 1)
        option = set_option(True)
        cost_on = wait_perf(lambda i: i["map_scale"] == 1 and i["scaled_planes"] == 0)
        p.command("tosprites")
        cost_turned = wait_perf(lambda i: i["map_scale"] > 1)
        lines.append(f"cost off {cost_off}")
        lines.append(f"cost on, nothing turned {cost_on}")
        lines.append(f"cost on, turned sprites {cost_turned}")
        if option:
            if cost_on["map_scale"] != 1 or cost_on["scaled_planes"] != 0 or \
                    cost_on["texture_mb"] > cost_off["texture_mb"] + 1 + ICON_PAGE_MB:
                fails.append(f"{case}: option on, nothing turned in view: {cost_on}; off: {cost_off}")
            if not 1 < cost_turned["map_scale"] <= MAX_SCALE or cost_turned["viewport_scale"] > MAX_SCALE:
                fails.append(f"{case}: option on, turned sprites: {cost_turned}, want map scale 2..{MAX_SCALE}")
        p.set_cvar("opendream.perf_display", "0")  # Its numbers are drawn over the map
        set_option(False)
        take("off_sprites", sprites_ready)
        option = set_option(True)
        take("on_sprites", sprites_ready)
        p.command("toship")
        take("on_ship", ship_ready)
        set_option(False)
        take("off_ship", ship_ready)
        p.command("board")
        take("off_board", board_ready)
        set_option(True)
        take("on_board", board_ready)
        set_option(False)
        p.command("tosprites")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
        return fails

    m = {}
    for state in ("off", "on"):
        if shots.get(f"{state}_sprites") is not None:
            m[state] = sprite_metrics(shots[f"{state}_sprites"])
            m[state]["outline"] = outline_width(shots[f"{state}_sprites"])
            m[state]["blur"] = blur_band(shots[f"{state}_sprites"])
        if shots.get(f"{state}_ship") is not None:
            m.setdefault(state, {})["ship"] = seam_metrics(shots[f"{state}_ship"], 30, 48 * SCALE, 32 * SCALE)
        if shots.get(f"{state}_board") is not None:
            m.setdefault(state, {})["board_seams"] = line_seams(shots[f"{state}_board"])
    for state, ms in m.items():
        for k, v in ms.items():
            lines.append(f"{state} {k} {v}")
    (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    if not option or "on" not in m or "off" not in m:
        return fails

    on, off = m["on"], m["off"]
    # Pixel-art filter at the map scale (the window's, at most MAX_SCALE): each turned square's edge is blended over
    # about one pixel of that scale (off: PIXEL_SCALE nearest, band 0; others bilinear in map pixels, band 2-4 px)
    # with no stair-step pixels
    band_max = 1.5 * max(1.0, SCALE / MAX_SCALE)
    for name in [f"sq{a}{ps}" for a in ANGLES[1:] for ps in ("p", "")] + ["sq2x30p"]:
        got, was = on[name], off[name]
        # At 2x in this 3x window a texel border can fall inside a screen pixel: a few steps (MISC-54: 0-12)
        if not got or not 0.3 <= got["band"] <= band_max or got["steps"] > max(5, 0.2 * was["steps"]):
            fails.append(f"{case}: {name} with the option on: {got}; off: {was}")
    for state in ("on", "off"):
        if m[state].get("ship", {}).get("seams", 1) != 0:
            fails.append(f"{case}: ship at 30 degrees, option {state}: {m[state].get('ship')}")
    # On board the host turns: its tile-filling sprites meet with no line between them
    if on.get("board_seams", 1) > 0 or off.get("board_seams", 1) > 0:
        fails.append(f"{case}: on board, host tile seam pixels: option on {on.get('board_seams')}, off {off.get('board_seams')}")
    # The hull is smooth too: ship tiles fade on their sides with no ship tile next to them (off: nearest, 956 steps)
    ship = on.get("ship", {})
    if ship.get("steps", 999) > max(5, 0.06 * off.get("ship", {}).get("steps", 0)) or not 0.3 <= ship.get("band", 0) <= band_max:
        fails.append(f"{case}: ship hull with the option on: {ship}; off: {off.get('ship')}")
    # Untransformed squares: as with the option off
    for name in ("sq0", "sq0p"):
        cx, cy = on[name]["centre"] if on[name] else (0, 0)
        a = box(shots["on_sprites"], cx, cy, 20 * SCALE)[0]
        b = box(shots["off_sprites"], cx, cy, 20 * SCALE)[0]
        if a.shape != b.shape or np.abs(a - b).max() > 1 / 255:
            fails.append(f"{case}: {name} not the same with the option on")
    if on["outline"] != off["outline"]:
        fails.append(f"{case}: outline {on['outline']} px with the option on, {off['outline']} off")
    if abs(on["blur"] - off["blur"]) > SCALE:
        fails.append(f"{case}: blur band {on['blur']} px with the option on, {off['blur']} off")
    return fails


# PERF-44: render targets made for each turn after the first (a map scale switch and back). Plane images were made
# again at each switch (73-244 Mpx in one frame on /tg/).
TURN_TARGETS_MAX = 1  # Before: 6 a turn in this scene (base, mouse map, 2 planes; made again at each switch)


def run_smoothturns(case, golden, odh, Probe, ProbeError):
    """smoothturns: scenes/smoothrot, option on. Turned sprites in view (map at scale), then none (back to 1 after
    the 2 s hold), 3 times. Render targets made (since start, probe status rt_made) in turns 2 and 3: at most
    TURN_TARGETS_MAX each."""
    p = Probe("odprobe", timeout=10)
    odh("scene", "smoothrot", 880, 711, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def wait_scale(check, timeout=8.0):
        end = time.time() + timeout
        while time.time() < end:
            if check(p.send("perf").get("map_scale", 0)):
                return True
            time.sleep(0.1)
        return False

    try:
        p.wait_ready()
        p.set_cvar(CVAR, "true")
        p.command("toplain")
        wait_scale(lambda s: s == 1)
        made = []
        for turn in range(3):
            before = p.send("status").get("rt_made", 0)
            p.command("tosprites")
            ok = wait_scale(lambda s: s > 1)
            p.command("toplain")
            ok = wait_scale(lambda s: s == 1) and ok
            time.sleep(0.5)  # Frames at scale 1 again
            if not ok:
                fails.append(f"{case}: turn {turn + 1}: the map scale did not switch")
            made.append(p.send("status").get("rt_made", 0) - before)
        print(f"  {case}: render targets made each turn {made}")
        for turn, n in enumerate(made[1:], 2):
            if n > TURN_TARGETS_MAX:
                fails.append(f"{case}: turn {turn}: {n} render targets made (at most {TURN_TARGETS_MAX}); all turns {made}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
