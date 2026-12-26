"""Second map controls and separate skin windows, like /tg/'s camera console and say box."""
import time

from PIL import Image

# Colours of scenes/caminvis used in the maps below
COLOURS = {"K": (0, 0, 0), ".": (96, 96, 96), "R": (255, 0, 0), "G": (0, 255, 0), "B": (0, 0, 255),
           "Y": (255, 255, 0), "W": (255, 255, 255), "T": (128, 64, 0)}
# BYOND 516: the 7x7 tiles of the main map and of "cam", with see_invisible 25 and 101. ? is not compared: BYOND hides
# a turf over see_invisible on the main map (black), OD still draws it.
CAMINVIS = {
    25: ("....... BB..... ....... ...W... YYY.... ??BGYG. RRR....", "....... BB..... ....... ...W... YYY.... TTBGYG. RRR...."),
    101: ("....... BBB.... ....... ...W... YYY.... T?BGYG. RRRRRR.", "....... BBB.... ....... ...W... YYY.... TTBGYG. RRRRRR."),
}


def tiles(im, left, size, want):
    """The colour letter of each tile in a 7x7 map, drawn at x = left with size x size pixels"""
    rows = []
    for y in range(7):
        row = ""
        for x in range(7):
            if want[y * 8 + x] == "?":
                row += "?"
                continue
            px = im.getpixel((int(left + (x + 0.5) * size / 7), int((y + 0.5) * size / 7)))
            row += min(COLOURS, key=lambda c: sum(abs(a - b) for a, b in zip(px, COLOURS[c])))
        rows.append(row)
    return " ".join(rows)


def run_caminvis(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe")
    odh("scene", case, 496, 280, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        for see, want in CAMINVIS.items():
            if see == 101:
                p.command("ghostsee")
            got, end = None, time.time() + 8
            while time.time() < end and got != want:
                p.framedump(1, 1)
                im = Image.open(sorted((p.dir / "framedump").glob("*.png"))[-1]).convert("RGB")
                got = (tiles(im, 0, 240, want[0]), tiles(im, 240, 240, want[1]))
                time.sleep(0.1)
            for name, g, w in zip(("main map", "cam"), got, want):
                if g != w:
                    fails.append(f"{case}: see_invisible {see}, {name} (rows from the top): {g}, want {w}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
