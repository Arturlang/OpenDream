"""Position and red value of the animated obj in scenes/animlook, for each frame that shows it.

  python -I measure.py <folder of PNGs>

Frames are named "<frame>_<ms>.png" like in a probe frame dump. The position goes from 0 at its tile to 1 at the end of the
slide, and red from 1 to 0.
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image


def pairs(folder):
    out = []
    for f in sorted(Path(folder).glob("*.png"), key=lambda f: int(f.stem.split("_")[-1])):
        im = np.asarray(Image.open(f).convert("RGB"), dtype=np.int16)
        ys, xs = np.nonzero(np.abs(im - 32).max(axis=2) <= 3)
        y0, x0 = ys.min(), xs.min()
        h = ys.max() - y0 + 1
        t = h / 7  # the map is 7 tiles high (view 3)
        cx = x0 + (xs.max() - x0 + 1) / 2
        row = im[int(y0 + h / 2 - t)]  # the row of tile y 6, the eye is on 5,5
        shown = np.nonzero((row[:, 2] > 200) & (row[:, 1] < 30))[0]
        if len(shown):
            left = (shown[0] - (cx - 1.5 * t)) / (2 * t)
            out.append((round(float(left), 2), round(int(row[(shown[0] + shown[-1]) // 2, 0]) / 255, 2)))
    return out


if __name__ == "__main__":
    for p in pairs(sys.argv[1]):
        print(*p)
