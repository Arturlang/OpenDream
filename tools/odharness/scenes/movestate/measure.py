"""Per frame of a film or frame dump of scenes/movestate: which states are drawn (pixel counts of their colours).

  python -I measure.py <folder of PNGs> [--rows]

Prints the frames as letters: body R red (rest), G/B green/blue (movement frames); overlay Y yellow (rest), C cyan
(movement); first.dmi obj M magenta (normal), W white (movement state, listed first in the file).
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image

COLOURS = {"R": (255, 0, 0), "G": (0, 255, 0), "B": (0, 0, 255), "Y": (255, 255, 0), "C": (0, 255, 255),
           "M": (255, 0, 255), "W": (255, 255, 255)}
MIN_PIXELS = 30


def frame_states(path):
    im = np.asarray(Image.open(path).convert("RGB"), dtype=np.int16)
    # Only the map: the box of the floor colour (a DreamSeeker shot has white window parts)
    floor = (np.abs(im - np.array((32, 32, 32), dtype=np.int16)).max(axis=2) <= 4)
    ys, xs = np.nonzero(floor)
    if len(ys):
        im = im[ys.min():ys.max() + 1, xs.min():xs.max() + 1]
    found = ""
    for k, c in COLOURS.items():
        n = int((np.abs(im - np.array(c, dtype=np.int16)).max(axis=2) <= 8).sum())
        if n >= MIN_PIXELS:
            found += k
    return found


def frame_ms(name):
    """Time of a frame from its file name: a film's "<ms>.png", a probe frame dump's "<frame>_<ms>.png"."""
    return int(Path(name).stem.split("_")[-1])


def measure(folder):
    """[(file, letters)] in time order. A frame dump keeps only frames that differ from the one before."""
    files = sorted(Path(folder).glob("*.png"), key=lambda f: frame_ms(f.name))
    return [(f.name, frame_states(f)) for f in files]


def summary(rows):
    """Milliseconds (each kept frame lasts to the next one): moving body (G or B), resting body (R), both, and the
    overlay and obj states with them. "frames" is the time filmed."""
    times = [frame_ms(n) for n, _ in rows]
    s = {"frames": 0, "move": 0, "rest": 0, "both": 0, "move_ovl_c": 0, "move_ovl_y": 0, "rest_ovl_y": 0,
         "rest_ovl_c": 0, "obj_m": 0, "obj_w": 0, "anim_b": 0}
    for i, (_, f) in enumerate(rows):
        w = times[i + 1] - times[i] if i + 1 < len(rows) else 17
        s["frames"] += w
        moving = "G" in f or "B" in f
        resting = "R" in f
        s["move"] += w * (moving and not resting)
        s["rest"] += w * (resting and not moving)
        s["both"] += w * (moving and resting)
        s["anim_b"] += w * ("B" in f)
        if moving and not resting:
            s["move_ovl_c"] += w * ("C" in f)
            s["move_ovl_y"] += w * ("Y" in f)
        if resting and not moving:
            s["rest_ovl_y"] += w * ("Y" in f)
            s["rest_ovl_c"] += w * ("C" in f)
        s["obj_m"] += w * ("M" in f)
        s["obj_w"] += w * ("W" in f)
    return s


if __name__ == "__main__":
    rows = measure(sys.argv[1])
    if "--rows" in sys.argv:
        print(" ".join(f"{n.split('.')[0]}:{f}" for n, f in rows))
    print(summary(rows))
