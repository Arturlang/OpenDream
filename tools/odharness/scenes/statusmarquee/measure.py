"""Per frame of scenes/statusmarquee: green text pixels inside the display's screen box (icon x 3..28, y 8..23 from
the top), outside it, the text's left and right edges in the box and its height (icon pixels; TinyUnicode caps 5).

  python -I measure.py <folder of PNGs>

Frames are a film's "<ms>.png" or a probe frame dump's "<frame>_<ms>.png".
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image


def map_box(im):
    floor = np.abs(im - 32).max(axis=2) <= 3
    ys, xs = np.nonzero(floor)
    y0, x0, y1, x1 = ys.min(), xs.min(), ys.max(), xs.max()
    mid = np.nonzero(floor[im.shape[0] // 2])[0]
    if len(mid) and mid.min() > 4:
        # Map between black bars: rows where the bar is black (a dark strip above may span the window)
        x0, x1 = mid.min(), mid.max()
        rows = np.nonzero(floor[:, x0 + 1] & ~floor[:, x0 - 3])[0]
        y0, y1 = rows.min(), rows.max()
    return x0, y0, x1, y1


def frame(path):
    """(inside, outside, left, right, height): green pixel counts in and out of the screen box; the text's edges and
    height in the box in icon px, or None"""
    im = np.asarray(Image.open(path).convert("RGB"), dtype=np.int16)
    x0, y0, x1, y1 = map_box(im)
    t = (y1 - y0 + 1) / 7  # view 3: 7 tiles
    s = t / 32
    tx = x0 + (x1 - x0 + 1) / 2 - t / 2  # the display is on the eye's tile, in the middle
    ty = y0 + (y1 - y0 + 1) / 2 - t / 2
    green = (im[:, :, 1] > 120) & (im[:, :, 0] < 100) & (im[:, :, 2] < 100)
    green[: int(y0)] = False
    bx0, bx1 = int(round(tx + 3 * s)), int(round(tx + 29 * s))
    by0, by1 = int(round(ty + 8 * s)), int(round(ty + 24 * s))
    box = np.zeros_like(green)
    box[by0:by1, bx0:bx1] = True
    inside = int((green & box).sum())
    outside = int((green & ~box).sum())
    cols = np.nonzero((green & box).any(axis=0))[0]
    rows_in = np.nonzero((green & box).any(axis=1))[0]
    if len(cols):
        height = round((rows_in.max() - rows_in.min() + 1) / s, 1)
        return inside, outside, round((cols.min() - tx) / s, 1), round((cols.max() - tx) / s, 1), height
    return inside, outside, None, None, None


def rows(folder):
    files = sorted(Path(folder).glob("*.png"), key=lambda f: int(f.stem.split("_")[-1]))
    return [(int(f.stem.split("_")[-1]), *frame(f)) for f in files]


if __name__ == "__main__":
    for ms, inside, outside, left, right, height in rows(sys.argv[1]):
        print(f"{ms:6d} ms  in {inside:5d}  out {outside:5d}  left {left}  right {right}  height {height}")
