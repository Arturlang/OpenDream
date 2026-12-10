"""Write tiles.dmi for scenes/shuttlecorner: solid tiles and four diagonal hull corners (the outer triangle clear,
as /tg/'s titanium shuttle_wall-N-diagonal states)."""
import sys
from pathlib import Path

from PIL import Image
from PIL.PngImagePlugin import PngInfo

SOLID = {"hostfloor": (0x20, 0xC0, 0x40), "space": (0, 0, 0x30), "shipfloor": (0x30, 0x50, 0xC0),
         "wall": (0x90, 0x90, 0x90), "mob": (255, 255, 255)}
WALL = SOLID["wall"]
# The clear outer triangle of each corner; x right, y down (image rows)
CLEAR = {"diag_sw": lambda x, y: x + (31 - y) < 31, "diag_se": lambda x, y: (31 - x) + (31 - y) < 31,
         "diag_nw": lambda x, y: x + y < 31, "diag_ne": lambda x, y: (31 - x) + y < 31}


def main():
    names = list(SOLID) + list(CLEAR)
    img = Image.new("RGBA", (32 * len(names), 32), (0, 0, 0, 0))
    px = img.load()
    for i, name in enumerate(names):
        for y in range(32):
            for x in range(32):
                if name in SOLID:
                    px[32 * i + x, y] = SOLID[name] + (255,)
                elif not CLEAR[name](x, y):
                    px[32 * i + x, y] = WALL + (255,)
    desc = "# BEGIN DMI\nversion = 4.0\n\twidth = 32\n\theight = 32\n"
    for name in names:
        desc += f'state = "{name}"\n\tdirs = 1\n\tframes = 1\n'
    desc += "# END DMI\n"
    info = PngInfo()
    info.add_text("Description", desc, zip=True)
    out = Path(__file__).with_name("tiles.dmi")
    img.save(out, "PNG", pnginfo=info)
    print("wrote", out)


if __name__ == "__main__":
    sys.exit(main())
