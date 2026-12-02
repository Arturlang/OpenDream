"""Height of each dot over time in a film of the animloop scene, and how many times each went up.
    python -I odh.py scene animloop 700 700 --wait 0
    python -I odh.py film by 17000 animloop --scene   (and od)
    python -I scenes/animloop/measure.py out/scene_animloop_by [out/scene_animloop_od]
A line for each dot: one character each 100 ms, 0 (rest, bottom) to 9 (top). Then the passes in one whole cycle
(between two 1 s rests of all dots)."""
import json, sys
from pathlib import Path
import numpy as np
from PIL import Image

NAMES = ["no loop", "loop=0", "loop=1", "loop=2", "loop=3", "loop=-1", "1 step loop=3"]


def dot_heights(path):
    """Screen y (centre) of each yellow dot, left to right. The dots are in different columns of pixels."""
    a = np.asarray(Image.open(path).convert("RGB")).astype(np.int16)
    mask = (a[:, :, 0] > 200) & (a[:, :, 1] > 200) & (a[:, :, 2] < 80)
    mask[:40] = False  # the title bar: BYOND's window icon has yellow in it
    cols = np.nonzero(mask.any(axis=0))[0]
    if not len(cols):
        return []
    out = []
    for run in np.split(cols, np.nonzero(np.diff(cols) > 1)[0] + 1):
        rows = np.nonzero(mask[:, run[0]:run[-1] + 1].any(axis=1))[0]
        out.append(float(rows.mean()))
    return out


def series(folder):
    """[(ms, [height of each dot in px above its rest place])]"""
    raw = []
    for f in sorted(Path(folder).glob("*.png"), key=lambda p: int(p.stem)):
        ys = dot_heights(f)
        if len(ys) == len(NAMES):
            raw.append((int(f.stem), ys))
    rest = max(max(ys) for _, ys in raw)  # the lowest place on the screen
    top = min(min(ys) for _, ys in raw)
    scale = 96 / (rest - top)
    return [(t, [(rest - y) * scale for y in ys]) for t, ys in raw]


def strips(data):
    lines = []
    for i, name in enumerate(NAMES):
        cells = {}
        for t, hs in data:
            cells[t // 100] = str(min(9, max(0, round(hs[i] / 96 * 9))))
        lines.append(f"{name:14} " + "".join(cells.get(k, "-") for k in range(max(cells) + 1)))
    return lines


def passes(data):
    """{name: passes} in the first whole cycle: from the end of a rest (all dots under 6 px for 0.5 s) to the next"""
    rests, since = [], None
    for t, hs in data:
        if max(hs[:6]) < 6:  # the one-step dot too is at rest then
            since = t if since is None else since
        else:
            if since is not None and t - since >= 500:
                rests.append(t)
            since = None
    if len(rests) < 2:
        return {"error": f"no whole cycle (rests end at {rests})"}
    out = {}
    for i, name in enumerate(NAMES):
        n, low = 0, True
        for t, hs in data:
            if not rests[0] <= t < rests[1] - 300:
                continue
            if low and hs[i] > 72:
                n, low = n + 1, False
            elif not low and hs[i] < 24:
                low = True
        out[name] = n
    return out


if __name__ == "__main__":
    for folder in sys.argv[1:]:
        data = series(folder)
        print(folder)
        print("\n".join(strips(data)))
        print(json.dumps(passes(data)))
