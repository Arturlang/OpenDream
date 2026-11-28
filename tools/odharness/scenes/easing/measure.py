"""Easing curves from film shots of the easing scene.
    python -I odh.py film by 4500 easing --scene   (and od)
    python -I scenes/easing/measure.py out/scene_easing_by [out/scene_easing_od]
Prints per curve and flag the progress (0..1 of the 48 px move) at each tenth of the 2 s animation."""
import sys
from pathlib import Path
import numpy as np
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
    # numpy, not a pixel loop: the loop took 12 s a film. In each column a dot is a run of rows with yellow pixels
    # (dots in a column are a tile or more apart; two that overlap are one dot, as before)
    l, t, r, b = rect
    tile = (r - l) / 9
    a = np.asarray(img)[t:b, l:r, :3].astype(np.int16)
    mask = (a[:, :, 0] > 200) & (a[:, :, 1] > 200) & (a[:, :, 2] < 80)
    found = []
    for c in range(9):
        sub = mask[:, int(c * tile):int((c + 1) * tile)]
        counts = sub.sum(axis=1)
        rows = np.nonzero(counts)[0]
        if not len(rows):
            continue
        for run in np.split(rows, np.nonzero(np.diff(rows) > 1)[0] + 1):
            my = t + float((run * counts[run]).sum() / counts[run].sum())
            found.append((c, (b - my) / tile * 32))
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
