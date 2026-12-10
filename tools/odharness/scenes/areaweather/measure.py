"""Samples of scenes/areaweather: per tile (x 1-9, y 1-9 of the 9x9 view) the colour at the tile middle (m) and in
the bottom-left 16x16 corner (c, where the "dot" and "yellow" 16 px icons are).

  python -I measure.py IMAGE X0 Y0      # X0 Y0: top-left pixel of the 288x288 map in IMAGE
"""
import sys
from PIL import Image


def sample(im, x0, y0):
    """{(x, y): {"m": rgb, "c": rgb}}, y 1 at the bottom"""
    im = im.convert("RGB")
    out = {}
    for x in range(1, 10):
        for y in range(1, 10):
            px = x0 + (x - 1) * 32
            py = y0 + (9 - y) * 32
            out[(x, y)] = {"m": im.getpixel((px + 24, py + 8)), "c": im.getpixel((px + 6, py + 26))}
    return out


def map_origin(im):
    """Top-left of the map: the top-left of the lit grey floor (tile 1,9; RGB 72,72,72 on both engines)"""
    im = im.convert("RGB")
    mask = Image.new("L", im.size)
    data = im.get_flattened_data() if hasattr(im, "get_flattened_data") else im.getdata()
    mask.putdata([255 if all(abs(c - 72) <= 3 for c in p) else 0 for p in data])
    box = mask.getbbox()
    return (box[0], box[1]) if box else None


if __name__ == "__main__":
    im = Image.open(sys.argv[1])
    x0, y0 = (int(sys.argv[2]), int(sys.argv[3])) if len(sys.argv) > 3 else map_origin(im)
    s = sample(im, x0, y0)
    print(f"origin {x0},{y0}")
    if len(sys.argv) > 5 and sys.argv[4] == "--json":
        import json
        json.dump({f"{x},{y}": v for (x, y), v in s.items()}, open(sys.argv[5], "w"), indent=0)
    for y in range(9, 0, -1):
        print(f"y{y} " + " ".join(f"{'%02x%02x%02x' % s[(x, y)]['m']}/{'%02x%02x%02x' % s[(x, y)]['c']}" for x in range(1, 10)))
