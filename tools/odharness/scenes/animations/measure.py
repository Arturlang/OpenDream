"""TGMC animations from film shots of the animations scene, to compare OD with BYOND.
    python -I odh.py film by 9000 animations --scene   (and od)
    python -I scenes/animations/measure.py out/scene_animations_by out/scene_animations_od
Per arrow and frame: turn (degrees), length of the arrow (scale), centre offset (px), colour and brightness of the
white bar (color, alpha). Each repeated arrow is aligned on its own start; the spins on their turn rate."""
import math
import sys
from pathlib import Path
from PIL import Image

NAMES = ["SpinAnimation", "animation_spin", "do_jitter_animation", "Shake", "animation_wrist_flick",
         "animation_toss_snatch", "animation_toss_flick", "animation_flash_color", "animation_horror_flick",
         "animatation_displace_reset", "animation_teleport_quick_out", "animation_teleport_quick_in",
         "animation_teleport_magic_out", "animation_teleport_magic_in", "animation_teleport_spooky_out",
         "animation_teleport_spooky_in", "animation_destruction_fade", "animation_destruction_knock_fade"]
FLOOR = (40, 40, 40)


def map_rect(img):
    w, h = img.size
    px = img.load()
    xs = [x for x in range(w) if px[x, h // 2][:3] == FLOOR]
    ys = [y for y in range(h) if px[w // 2, y][:3] == FLOOR]
    return min(xs), min(ys), max(xs) + 1, max(ys) + 1


def cell(i):
    """Map tile (x from 1, y from 1 at the bottom) of arrow i, as the scene places them"""
    return i % 9 + 1, 8 - 2 * (i // 9)


def look(img, rect, i):
    """(turn, length, dx, dy, bar colour, coverage) of arrow i; None if not seen"""
    l, t, r, b = rect
    tile = (r - l) / 9
    tx, ty = cell(i)
    # Centre of the tile in the shot; the box reaches half a tile left and right, a tile up and down
    cx, cy = l + (tx - 0.5) * tile, b - (ty - 0.5) * tile
    px = img.load()
    white, red, cols = [], [], []
    for y in range(int(cy - tile), int(cy + tile)):
        for x in range(int(cx - tile * 0.5), int(cx + tile * 0.5)):
            p = px[x, y]
            d = abs(p[0] - 40) + abs(p[1] - 40) + abs(p[2] - 40)
            if d < 30:
                continue
            if p[0] > p[1] + 60 and p[0] > p[2] + 60:
                red.append((x, y))
            else:
                white.append((x, y))
                cols.append(p)
    if len(white) < 3 or len(red) < 2:
        return None
    wx, wy = sum(p[0] for p in white) / len(white), sum(p[1] for p in white) / len(white)
    rx, ry = sum(p[0] for p in red) / len(red), sum(p[1] for p in red) / len(red)
    # Turn clockwise from pointing up, as BYOND's matrix Turn
    turn = math.degrees(math.atan2(rx - wx, wy - ry)) % 360
    length = math.hypot(rx - wx, ry - wy) / tile * 32
    col = tuple(round(sum(c[k] for c in cols) / len(cols)) for k in range(3))
    return turn, length, (wx - cx) / tile * 32, (cy - wy) / tile * 32, col, (len(white) + len(red)) / tile ** 2


def measure(folder):
    files = sorted(Path(folder).glob("*.png"), key=lambda f: int(f.stem))
    rect = None
    out = {n: [] for n in NAMES}
    for f in files:
        img = Image.open(f).convert("RGB")
        rect = rect or map_rect(img)
        for i, n in enumerate(NAMES):
            out[n].append((int(f.stem), look(img, rect, i)))
    return out


def rest(a, b):
    """Two looks the same to the eye"""
    if a is None or b is None:
        return a is b
    return (abs((a[0] - b[0] + 180) % 360 - 180) < 4 and abs(a[1] - b[1]) < 1 and abs(a[2] - b[2]) < 0.7
            and abs(a[3] - b[3]) < 0.7 and max(abs(x - y) for x, y in zip(a[4], b[4])) < 20)


def runs(series):
    """Start times: a change after at least 400 ms at rest"""
    starts, still_since = [], None
    for k in range(1, len(series)):
        t, s = series[k]
        if rest(series[k - 1][1], s):
            still_since = still_since if still_since is not None else series[k - 1][0]
        else:
            if still_since is not None and t - still_since >= 400:
                starts.append(series[k - 1][0])
            still_since = None
    return starts


def at(series, t):
    return min(series, key=lambda s: abs(s[0] - t))[1]


def spin_rate(series):
    """Degrees per second, from the unwrapped turn"""
    pts = [(t, s[0]) for t, s in series if s]
    total, prev = 0.0, None
    for t, a in pts:
        if prev is not None:
            total += (a - prev + 180) % 360 - 180
        prev = a
    return total / ((pts[-1][0] - pts[0][0]) / 1000) if len(pts) > 1 else 0


def fmt(s):
    if s is None:
        return "   (none)"
    return f"turn {s[0]:5.0f} len {s[1]:4.1f} off {s[2]:+5.1f},{s[3]:+5.1f} rgb {s[4]} cov {s[5]:.2f}"


def report(by, od, step=100, span=3000):
    for n in NAMES:
        print(f"== {n}")
        if n in ("SpinAnimation", "animation_spin"):
            lens = lambda ser: [s[1] for _, s in ser if s]
            print(f"   rate deg/s  BYOND {spin_rate(by[n]):7.1f}  OD {spin_rate(od[n]):7.1f}")
            print(f"   length      BYOND {min(lens(by[n])):.1f}..{max(lens(by[n])):.1f}  "
                  f"OD {min(lens(od[n])):.1f}..{max(lens(od[n])):.1f}")
            continue
        sb, so = runs(by[n]), runs(od[n])
        if not sb or not so:
            print(f"   no start found (BYOND {sb}, OD {so})")
            continue
        for t in range(0, span + 1, step):
            b, o = at(by[n], sb[0] + t), at(od[n], so[0] + t)
            mark = "" if rest(b, o) else "  <<"
            print(f"   {t:5d}  BYOND {fmt(b)}\n          OD    {fmt(o)}{mark}")


if __name__ == "__main__":
    report(measure(sys.argv[1]), measure(sys.argv[2]))
