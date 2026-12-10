"""Write tiles.dmi for scenes/smoothrot: a black floor, a 16x16 white square in a 32x32 icon, a white ship tile."""
import sys
from pathlib import Path

from PIL import Image
from PIL.PngImagePlugin import PngInfo


def square(x, y):
    return 8 <= x < 24 and 8 <= y < 24


STATES = {
    "floor": lambda x, y: (0, 0, 0, 255),
    "sq": lambda x, y: (255, 255, 255, 255) if square(x, y) else (0, 0, 0, 0),
    "ship": lambda x, y: (255, 255, 255, 255),
    "grey": lambda x, y: (128, 128, 128, 255),
}


def main():
    names = list(STATES)
    img = Image.new("RGBA", (32 * len(names), 32), (0, 0, 0, 0))
    px = img.load()
    for i, name in enumerate(names):
        for y in range(32):
            for x in range(32):
                px[32 * i + x, y] = STATES[name](x, y)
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
