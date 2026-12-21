"""Colours over time of scenes/moveonly: the resting "spin" obj (4,6), the resting "both" obj (6,6), the mover (row 4).

  python -I measure.py <folder of PNGs>

Frames are a film's "<ms>.png" or a probe frame dump's "<frame>_<ms>.png". Letters: R G B Y red/green/blue/yellow,
M magenta, C cyan, W white, "." none.
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image

NAMES = {(255, 0, 0): "R", (0, 255, 0): "G", (0, 0, 255): "B", (255, 255, 0): "Y", (255, 0, 255): "M",
         (0, 255, 255): "C", (255, 255, 255): "W"}


def letter(px):
    for c, n in NAMES.items():
        if max(abs(int(a) - b) for a, b in zip(px[:3], c)) <= 10:
            return n
    return "."


def frame_letters(path):
    im = np.asarray(Image.open(path).convert("RGB"), dtype=np.int16)
    floor = np.abs(im - 32).max(axis=2) <= 3
    ys, xs = np.nonzero(floor)
    y0, x0 = ys.min(), xs.min()
    h = ys.max() - y0 + 1
    t = h / 7  # view 3: 7 tiles high
    cx = x0 + (xs.max() - x0 + 1) / 2

    def at(x, y):  # the eye's tile 5,5 is the centre
        return letter(im[int(y0 + h / 2 - (y - 5) * t), int(cx + (x - 5) * t)])

    mover = "."
    row_y = int(y0 + h / 2 + t)
    for x in range(int(x0), int(xs.max()), max(1, int(t / 4))):
        if letter(im[row_y, x]) != ".":
            mover = letter(im[row_y, x])
            break
    return at(4, 6) + at(6, 6) + mover


def runs(folder):
    """[[letters, first ms, last ms]] in time order"""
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
        print(f"{a:6d}-{b:6d} ms  rest_spin={key[0]} rest_both={key[1]} mover={key[2]}")
