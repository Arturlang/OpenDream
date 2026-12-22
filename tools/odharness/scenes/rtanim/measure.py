"""Per frame of scenes/rtanim: the holo's visible band (0-3 from the top, A all, . none), the two eyes' colour
(R red lid shown, B blue body only), the KEEP_TOGETHER holo's band, the holoray's band, the turned eye's colour
(lid4: R south, G north, Y east, M west).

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
    y0, x0, y1, x1 = ys.min(), xs.min(), ys.max(), xs.max()
    mid = np.nonzero(floor[im.shape[0] // 2])[0]
    if len(mid) and mid.min() > 4:
        # Map between black bars: rows where the bar is black (a dark strip above may span the window)
        x0, x1 = mid.min(), mid.max()
        rows = np.nonzero(floor[:, x0 + 1] & ~floor[:, x0 - 3])[0]
        y0, y1 = rows.min(), rows.max()
    h = y1 - y0 + 1
    t = h / 7  # view 3: 7 tiles high
    cx = x0 + (x1 - x0 + 1) / 2
    cy = y0 + h / 2

    def tile_px(x, y, fx, fy):  # fx, fy: 0..1 inside the tile from its top left
        return im[int(cy - (y - 5) * t - t / 2 + fy * t), int(cx + (x - 5) * t - t / 2 + fx * t)]

    def holo(y, x=3):
        bands = ""
        for k in range(4):
            px = tile_px(x, y, 0.5, (k + 0.5) / 4)
            bands += str(k) if px.min() > 200 else ""
        return "A" if len(bands) == 4 else (bands or ".")

    def eye(x, y=5):
        px = [int(v) for v in tile_px(x, y, 0.5, 0.5)]
        for name, c in (("R", (255, 0, 0)), ("B", (0, 0, 255)), ("G", (0, 255, 0)), ("Y", (255, 255, 0)),
                        ("M", (255, 0, 255))):
            if max(abs(a - b) for a, b in zip(px, c)) <= 60:
                return name
        return "."

    return holo(5), eye(5), eye(7), holo(7), holo(7, 7), eye(5, 3), eye(3, 3), eye(7, 3), eye(5, 7)


def runs(folder):
    """[[(holo, eye kt, eye flat, holo kt, ray, eye turned), first ms, last ms]] in time order"""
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
        print(f"{a:6d}-{b:6d} ms  holo={key[0]} eye_kt={key[1]} eye_flat={key[2]} holo_kt={key[3]} ray={key[4]} eye_turned={key[5]} eye_nested={key[6]} eye_late={key[7]} eye_far={key[8]}")
