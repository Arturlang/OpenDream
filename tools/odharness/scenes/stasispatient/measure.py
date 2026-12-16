"""scenes/stasispatient: line up a shot with another on the plain human at 1,8, then per cell numbers.

    python -I measure.py a.png b.png [out_dir]    per cell: mean, share off by > 4, max; ring bounds
"""
import sys
from pathlib import Path

from PIL import Image, ImageChops, ImageStat

TILE = 32
MAP_H = 9
# name: tile (x, y), y up as in DM
CELLS = {"plain": (1, 8), "stand1": (4, 8), "stand2": (7, 8), "stand3": (10, 8),
         "bed2": (1, 5), "bed4": (4, 5), "bed1": (7, 5), "bed8": (10, 5),
         "bigkt": (1, 2), "bigplain": (4, 2), "biglying": (7, 2), "plain2": (10, 2)}
MARGIN = 12


def map_corner(im):
    """Top left of the map: the first row and column with many pixels of the floor colour (the commonest)"""
    floor = max(im.getcolors(1 << 24))[1]
    px = im.load()
    w, h = im.size
    cols = [x for x in range(w) if sum(px[x, y] == floor for y in range(0, h, 2)) > 40]
    rows = [y for y in range(h) if sum(px[x, y] == floor for x in range(0, w, 2)) > 40]
    if not cols or not rows:
        return None
    return cols[0], rows[0]


def origin(im, ref=None):
    """Map top left in im. With ref (an image and its origin), the place near it that lines up the plain human."""
    first = map_corner(im)
    if first is None or ref is None:
        return first
    rim, ro = ref
    best = None
    for dy in range(-3, 4):
        for dx in range(-3, 4):
            o = (first[0] + dx, first[1] + dy)
            d = diff(im, o, rim, ro, "plain")[0]
            if best is None or d < best[0]:
                best = (d, o)
    return best[1]


def box(o, name, margin=MARGIN):
    x, y = CELLS[name]
    left = o[0] + (x - 1) * TILE - margin
    top = o[1] + (MAP_H - y) * TILE - margin
    return left, top, left + TILE + 2 * margin, top + TILE + 2 * margin


def diff(a, oa, b, ob, name, off=4):
    """(mean per channel, % of pixels off by more than off, max) of a cell"""
    d = ImageChops.difference(a.crop(box(oa, name)).convert("RGB"), b.crop(box(ob, name)).convert("RGB"))
    worst = [max(p) for p in d.getdata()]
    return sum(ImageStat.Stat(d).mean) / 3, 100 * sum(w > off for w in worst) / len(worst), max(worst)


def outside(im, o, name, floor):
    """Pixels outside the cell's own tile that are not floor (drawn past the tile: WAVE_BOUNDED cuts at the icon)"""
    px = im.load()
    left, top, right, bottom = box(o, name)
    n = 0
    for y in range(top, bottom):
        for x in range(left, right):
            if left + MARGIN <= x < right - MARGIN and top + MARGIN <= y < bottom - MARGIN:
                continue
            p = px[x, y][:3]
            if max(abs(p[i] - floor[i]) for i in range(3)) > 8:
                n += 1
    return n


def floor_colour(im, o):
    return im.getpixel((o[0] + 2 * TILE + 16, o[1] + 16))[:3]


def compare(a, b):
    """{cell: (mean, share %, max, outside a, outside b)} of shots a and b (images)"""
    a, b = a.convert("RGB"), b.convert("RGB")
    ob = origin(b)
    oa = origin(a, (b, ob))
    if oa is None or ob is None:
        return None
    fa, fb = floor_colour(a, oa), floor_colour(b, ob)
    return {n: diff(a, oa, b, ob, n) + (outside(a, oa, n, fa), outside(b, ob, n, fb)) for n in CELLS}


def side_by_side(a, b, out, scale=4):
    """Each cell: a, b, and |a - b| x4, scaled up"""
    a, b = a.convert("RGB"), b.convert("RGB")
    ob = origin(b)
    oa = origin(a, (b, ob))
    cw = TILE + 2 * MARGIN
    sheet = Image.new("RGB", (cw * 3 * scale + 2 * scale, cw * len(CELLS) * scale), (0, 0, 0))
    for i, n in enumerate(CELLS):
        ca, cb = a.crop(box(oa, n)), b.crop(box(ob, n))
        d = ImageChops.difference(ca, cb).point(lambda v: min(255, v * 4))
        for j, c in enumerate((ca, cb, d)):
            sheet.paste(c.resize((cw * scale, cw * scale), Image.NEAREST), (j * (cw * scale + scale), i * cw * scale))
    sheet.save(out)


if __name__ == "__main__":
    A, B = Image.open(sys.argv[1]), Image.open(sys.argv[2])
    res = compare(A, B)
    if res is None:
        sys.exit("plain human not found")
    for n, (m, s, mx, oa, ob) in res.items():
        print(f"{n:9} mean {m:5.2f}  off>4 {s:5.1f}%  max {mx:3}  outside tile a {oa:3} b {ob:3}")
    if len(sys.argv) > 3:
        side_by_side(A, B, Path(sys.argv[3]) / "cells.png")
