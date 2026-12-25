"""Cases for the bloom filter, using scenes/bloom."""
import numpy as np
from pathlib import Path
from PIL import Image

HERE = Path(__file__).resolve().parent
SCENE = HERE.parent / "scenes" / "bloom"
OUT = HERE.parent / "out"
CELLS = 30
OFF_BY = 3  # of 255


def cells(path):
    """The 96 px cells of a frame. Cell 0 starts at a marker icon with the color 32,32,128 in its corner."""
    img = np.asarray(Image.open(path).convert("RGB")).astype(int)
    ys, xs = np.nonzero((abs(img - (32, 32, 128)) <= 1).all(axis=2))
    x0, y0 = xs.min() - 16, ys.min() - 16
    return [img[y0 + 96 * (i // 6):y0 + 96 * (i // 6 + 1), x0 + 96 * (i % 6):x0 + 96 * (i % 6 + 1)] for i in range(CELLS)]


def run_bloom(case, golden, odh):
    """Bloom filters on icons and on a plane compared to BYOND, pixel by pixel"""
    fails = []
    for define, name in (("BLACK", "byond.png"), ("GREY", "byond_GREY.png"), ("PLANE", "byond_PLANE.png")):
        odh("scene", "bloom", 640, 600, "--od-only", "--wait", 1, "--shot", "-D", define)
        want, got = cells(SCENE / name), cells(OUT / f"scene_bloom_{define}_od.png")
        off = [int(abs(a - b).max()) for a, b in zip(want, got)]
        print(f"  {case}: {define}: largest difference {max(off)} of 255, in cell {off.index(max(off))}")
        fails += [f"{case}: {define}: cell {i} is off by {d}" for i, d in enumerate(off) if d > OFF_BY]

    odh("scene", "bloom", 640, 600, "--od-only", "--wait", 1, "--shot", "-D", "PLANE", "--cvar", "opendream.light_bloom=false")
    got = cells(OUT / "scene_bloom_PLANE_od.png")
    off = int(abs(got[1] - got[2]).max())  # the same icon, neither glows
    glow = int(got[1][:, :36].max())
    print(f"  {case}: PLANE with Bloom off: {glow} beside the icon")
    if off or glow:
        fails.append(f"{case}: Bloom is off, but a plane glows: {glow}, {off}")
    return fails
