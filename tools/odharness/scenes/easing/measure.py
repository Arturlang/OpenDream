"""Easing curves from film shots of the easing scene.
    python -I odh.py film by 7000 easing --scene   (and od)
    python -I scenes/easing/measure.py out/scene_easing_by [out/scene_easing_od]
Prints per curve and flag the progress (0..1 of the 48 px move) at each tenth of the 2 s animation."""
import sys
from pathlib import Path
from PIL import Image

CURVES = ["LINEAR", "SINE", "CIRCULAR", "CUBIC", "BOUNCE", "ELASTIC", "BACK", "QUAD", "JUMP"]
FLAGS = ["none", "IN", "OUT", "IN|OUT"]


def map_rect(img):
    """Bounding box of the floor colour (40, 40, 40)"""
    w, h = img.size
    px = img.load()
    xs = [x for x in range(w) if px[x, h // 2][:3] == (40, 40, 40)]
    ys = [y for y in range(h) if px[w // 2, y][:3] == (40, 40, 40)]
    return min(xs), min(ys), max(xs) + 1, max(ys) + 1


def dots(img, rect):
    """(column, world y in px from the map bottom) of each yellow dot"""
    l, t, r, b = rect
    tile = (r - l) / 9
    px = img.load()
    seen, found = set(), []
    for y in range(t, b):
        for x in range(l, r):
            p = px[x, y]
            if p[0] > 200 and p[1] > 200 and p[2] < 80 and (x, y) not in seen:
                pts, stack = [], [(x, y)]
                while stack:
                    cx, cy = stack.pop()
                    if (cx, cy) in seen or not (l <= cx < r and t <= cy < b):
                        continue
                    q = px[cx, cy]
                    if not (q[0] > 200 and q[1] > 200 and q[2] < 80):
                        continue
                    seen.add((cx, cy))
                    pts += [(cx, cy)]
                    stack += [(cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1)]
                mx = sum(p[0] for p in pts) / len(pts)
                my = sum(p[1] for p in pts) / len(pts)
                found.append((int((mx - l) // tile), (b - my) / tile * 32))
    return found


def measure(folder):
    files = sorted(Path(folder).glob("*.png"))
    frames = []
    for f in files:
        img = Image.open(f).convert("RGB")
        frames.append((int(f.stem), dots(img, map_rect(img))))
    # Rest place of row 0: the lowest y of LINEAR (it never dips)
    base = min(y for t, d in frames for c, y in d if c == 0)
    series = {}
    for t, d in frames:
        for c in range(9):
            ys = sorted(y for cc, y in d if cc == c)
            if len(ys) != 4:
                continue  # two dots overlap in this frame
            for row, y in enumerate(ys):
                series.setdefault((c, row), []).append((t, (y - base - row * 64) / 48))
    return series


def restart_times(points):
    """Times where progress drops from near 1 to near 0"""
    out = []
    for (t0, p0), (t1, p1) in zip(points, points[1:]):
        if p0 > 0.6 and p1 < 0.3:
            out.append(t1)
    return out


def table(series):
    lin = sorted(series.get((0, 0), []))
    starts = restart_times(lin)
    if not starts:
        raise ValueError("no restart seen in LINEAR (the animation never ends, or film for longer)")
    res = {}
    for (c, row), pts in series.items():
        prog = {}
        for t, p in sorted(pts):
            for s in starts:
                dt = (t - s) / 2000
                if -0.05 <= dt <= 1.05:
                    prog.setdefault(round(dt * 10), []).append(p)
        res[(c, row)] = {k: sum(v) / len(v) for k, v in prog.items()}
    return res


def main():
    tables = [table(measure(f)) for f in sys.argv[1:]]
    for c, curve in enumerate(CURVES):
        for row, flag in enumerate(FLAGS):
            for i, tab in enumerate(tables):
                cells = tab.get((c, row), {})
                line = " ".join(f"{cells[k]:5.2f}" if k in cells else "   . " for k in range(11))
                print(f"{curve:8} {flag:6} {'BY' if i == 0 else 'OD'} {line}")
        print()


if __name__ == "__main__":
    main()
