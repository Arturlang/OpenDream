"""Brightness of the three beam rows of scenes/kingbeam in each frame of a film (odh.py film, framedump).
  python -I measure.py <frames dir>
Prints per frame: ms, then the mean of the brightest channel in a 9 px band around each row, top to bottom
(row y=6 game path, y=4 segments alone, y=2 visuals alone), 0..255 over the beam's middle columns."""
import sys
from pathlib import Path


def frame_ms(p):
    return int(p.stem.split("_")[-1]) if "_" in p.stem else int(p.stem)


def rows_of(im):
    """y of the three beam rows: the brightest rows of the middle column, 20 px apart or more"""
    w, h = im.size
    px = im.load()
    x = w // 2
    # the beam starts at tile 2: its rows are dark at the left edge (BYOND's input bar is not)
    lum = sorted(((max(px[x, y][:3]), y) for y in range(h) if max(px[8, y][:3]) < 40), reverse=True)
    found = []
    for v, y in lum:
        if v < 40:
            break
        if all(abs(y - f) > 20 for f in found):
            found.append(y)
        if len(found) == 3:
            break
    return sorted(found)


def levels(im, rows):
    w, _ = im.size
    px = im.load()
    out = []
    for r in rows:
        vals = [max(px[x, y][:3]) for y in range(r - 4, r + 5) for x in range(w // 2 - 100, w // 2 + 60)]
        out.append(sum(vals) / len(vals))
    return out


def measure(frames):
    from PIL import Image
    ims = [(frame_ms(p), Image.open(p).convert("RGB")) for p in frames]
    rows = None
    for _, im in reversed(ims):
        rows = rows_of(im)
        if len(rows) == 3:
            break
    if not rows or len(rows) < 3:
        return None, []
    return rows, [(ms, levels(im, rows)) for ms, im in ims]


if __name__ == "__main__":
    d = Path(sys.argv[1])
    frames = sorted(d.glob("*.png"), key=frame_ms)
    rows, res = measure(frames)
    print("rows", rows)
    for ms, lv in res:
        print(ms, " ".join(f"{v:5.1f}" for v in lv))
