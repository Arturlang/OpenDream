"""Per frame of scenes/rtanim: the holo's visible band (0-3 from the top, A all, . none), the two eyes' colour
(R red lid shown, B blue body only), the KEEP_TOGETHER holo's band, the holoray's band.

  python -I measure.py <folder of PNGs>

Frames are a film's "<ms>.png" or a probe frame dump's "<frame>_<ms>.png".
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image


def frame_letters(path):
    im = np.asarray(Image.open(path).convert("RGB"), dtype=np.int16)
    floor = np.abs(im - 32).max(axis=2) <= 3
    ys, xs = np.nonzero(floor)
    y0, x0 = ys.min(), xs.min()
    h = ys.max() - y0 + 1
    t = h / 7  # view 3: 7 tiles high
    cx = x0 + (xs.max() - x0 + 1) / 2
    cy = y0 + h / 2

    def tile_px(x, y, fx, fy):  # fx, fy: 0..1 inside the tile from its top left
        return im[int(cy - (y - 5) * t - t / 2 + fy * t), int(cx + (x - 5) * t - t / 2 + fx * t)]

    def holo(y, x=3):
        bands = ""
        for k in range(4):
            px = tile_px(x, y, 0.5, (k + 0.5) / 4)
            bands += str(k) if px.min() > 200 else ""
        return "A" if len(bands) == 4 else (bands or ".")

    def eye(x):
        px = tile_px(x, 5, 0.5, 0.5)
        if px[0] > 200 and px[2] < 60:
            return "R"
        if px[2] > 200 and px[0] < 60:
            return "B"
        return "."

    return holo(5), eye(5), eye(7), holo(7), holo(7, 7)


def runs(folder):
    """[[(holo, eye kt, eye flat, holo kt, ray), first ms, last ms]] in time order"""
    files = sorted(Path(folder).glob("*.png"), key=lambda f: int(f.stem.split("_")[-1]))
    out = []
    for f in files:
        key = frame_letters(f)
        ms = int(f.stem.split("_")[-1])
        if out and out[-1][0] == key:
            out[-1][2] = ms
        else:
            out.append([key, ms, ms])
    return out


if __name__ == "__main__":
    for key, a, b in runs(sys.argv[1]):
        print(f"{a:6d}-{b:6d} ms  holo={key[0]} eye_kt={key[1]} eye_flat={key[2]} holo_kt={key[3]} ray={key[4]}")
