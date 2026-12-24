"""Write tiles.dmi for scenes/shuttleheight: ground, walls, things, mobs and a small ship, 32x32."""
import random
import sys
from pathlib import Path

from PIL import Image, ImageDraw
from PIL.PngImagePlugin import PngInfo

CLEAR = (0, 0, 0, 0)


def noise(base, spread, seed, blotches=0):
    r = random.Random(seed)
    im = Image.new("RGBA", (32, 32))
    for y in range(32):
        for x in range(32):
            d = r.randint(-spread, spread)
            im.putpixel((x, y), tuple(max(0, min(255, c + d)) for c in base) + (255,))
    d = ImageDraw.Draw(im)
    for _ in range(blotches):
        x, y, w = r.randint(0, 28), r.randint(0, 28), r.randint(2, 5)
        k = r.choice((-14, 12))
        d.ellipse((x, y, x + w, y + w), fill=tuple(max(0, min(255, c + k)) for c in base) + (255,))
    return im


def flat(colour):
    return Image.new("RGBA", (32, 32), colour + (255,))


def drawn(fn, base=None):
    im = base.copy() if base else Image.new("RGBA", (32, 32), CLEAR)
    fn(ImageDraw.Draw(im))
    return im


def rock(d):
    d.rectangle((0, 0, 31, 31), fill=(92, 82, 72, 255))
    for x, y, w, h, c in ((1, 1, 14, 9, 112), (16, 2, 14, 11, 104), (2, 12, 10, 9, 100), (13, 14, 17, 8, 116), (1, 22, 16, 8, 108), (18, 23, 12, 8, 98)):
        d.rectangle((x, y, x + w, y + h), fill=(c, c - 10, c - 22, 255), outline=(60, 52, 46, 255))


def crate(d):
    d.rectangle((3, 5, 28, 28), fill=(150, 104, 52, 255), outline=(82, 54, 24, 255))
    for y in (11, 17, 23):
        d.line((4, y, 27, y), fill=(110, 74, 34, 255))
    d.line((4, 6, 27, 27), fill=(180, 132, 74, 255), width=2)


def tank(d):
    d.ellipse((4, 18, 27, 30), fill=(40, 90, 60, 255))
    d.rectangle((4, 8, 27, 24), fill=(52, 128, 84, 255))
    d.ellipse((4, 2, 27, 14), fill=(74, 156, 106, 255), outline=(28, 70, 46, 255))
    d.rectangle((4, 15, 27, 18), fill=(230, 200, 60, 255))


def tree(d):
    d.rectangle((14, 20, 18, 31), fill=(86, 60, 36, 255))
    for x, y, w, c in ((3, 6, 16, 70), (12, 4, 17, 82), (7, 0, 17, 96), (8, 9, 17, 88)):
        d.ellipse((x, y, x + w, y + w), fill=(28, c, 34, 255))


def marine(d):
    d.rectangle((11, 21, 14, 30), fill=(70, 74, 52, 255))
    d.rectangle((17, 21, 20, 30), fill=(70, 74, 52, 255))
    d.rectangle((9, 11, 22, 21), fill=(104, 112, 72, 255), outline=(50, 54, 34, 255))
    d.rectangle((6, 16, 25, 18), fill=(44, 44, 48, 255))
    d.ellipse((11, 2, 20, 12), fill=(222, 178, 140, 255))
    d.pieslice((10, 1, 21, 12), 180, 360, fill=(86, 94, 58, 255))


def pilot(d):
    d.rectangle((9, 12, 22, 29), fill=(235, 235, 240, 255), outline=(90, 90, 110, 255))
    d.ellipse((10, 2, 21, 13), fill=(60, 110, 200, 255), outline=(30, 50, 100, 255))


def xeno(d):
    d.ellipse((5, 12, 26, 28), fill=(66, 40, 92, 255), outline=(30, 16, 46, 255))
    d.ellipse((9, 1, 22, 16), fill=(88, 56, 120, 255), outline=(30, 16, 46, 255))
    d.line((26, 22, 31, 12), fill=(66, 40, 92, 255), width=3)
    d.line((8, 26, 3, 31), fill=(66, 40, 92, 255), width=3)
    d.line((23, 26, 28, 31), fill=(66, 40, 92, 255), width=3)


def deck(d):
    d.rectangle((0, 0, 31, 31), fill=(108, 114, 124, 255), outline=(82, 88, 98, 255))
    for x, y in ((3, 3), (28, 3), (3, 28), (28, 28)):
        d.point((x, y), fill=(150, 156, 166, 255))
    d.rectangle((9, 9, 22, 22), outline=(96, 102, 112, 255))


def hull(d):
    d.rectangle((0, 0, 31, 31), fill=(62, 74, 58, 255), outline=(36, 44, 34, 255))
    d.rectangle((3, 3, 28, 28), fill=(78, 92, 72, 255))
    d.line((3, 28, 28, 28), fill=(48, 58, 44, 255), width=2)


def glass(d):
    d.rectangle((0, 0, 31, 31), fill=(62, 74, 58, 255), outline=(36, 44, 34, 255))
    d.rectangle((4, 4, 27, 27), fill=(120, 196, 226, 255))
    d.line((8, 22, 20, 8), fill=(214, 240, 250, 255), width=3)


def engine(d):
    d.rectangle((0, 0, 31, 31), fill=(62, 74, 58, 255), outline=(36, 44, 34, 255))
    d.rectangle((6, 4, 25, 24), fill=(150, 150, 156, 255), outline=(50, 50, 56, 255))
    d.rectangle((8, 24, 23, 31), fill=(255, 150, 40, 255))
    d.rectangle((12, 24, 19, 31), fill=(255, 236, 150, 255))


def console(d):
    d.rectangle((3, 6, 28, 26), fill=(52, 58, 72, 255), outline=(24, 28, 36, 255))
    d.rectangle((6, 9, 25, 20), fill=(60, 210, 120, 255))


def roof(d):
    d.rectangle((0, 0, 31, 31), fill=(142, 78, 62, 255))
    for y in range(0, 32, 8):
        d.line((0, y, 31, y), fill=(108, 56, 44, 255))
        for x in range((y // 8 % 2) * 8, 32, 16):
            d.line((x, y, x, y + 7), fill=(118, 62, 50, 255))


def wall(d):
    d.rectangle((0, 0, 31, 31), fill=(120, 122, 128, 255), outline=(66, 68, 74, 255))
    d.rectangle((4, 4, 27, 27), fill=(142, 144, 150, 255))


def room(d):
    d.rectangle((0, 0, 31, 31), fill=(168, 158, 132, 255), outline=(140, 130, 106, 255))


def star(d):
    r = random.Random(7)
    d.rectangle((0, 0, 31, 31), fill=(6, 8, 18, 255))
    for _ in range(5):
        d.point((r.randint(0, 31), r.randint(0, 31)), fill=(200, 210, 240, 255))


STATES = {
    "grass1": noise((74, 104, 56), 7, 1, 5), "grass2": noise((74, 104, 56), 7, 2, 7), "grass3": noise((78, 108, 58), 7, 3, 4),
    "dirt": noise((128, 104, 74), 8, 4, 6), "rock": drawn(rock), "crate": drawn(crate), "tank": drawn(tank), "tree": drawn(tree),
    "marine": drawn(marine), "pilot": drawn(pilot), "xeno": drawn(xeno), "deck": drawn(deck), "hull": drawn(hull),
    "glass": drawn(glass), "engine": drawn(engine), "console": drawn(console), "roof": drawn(roof), "wall": drawn(wall), "room": drawn(room), "stars": drawn(star),
    "haze": Image.new("RGBA", (32, 32), (150, 180, 220, 14)),
    # One plain colour each, for the tests to find
    "pad": flat((0xC0, 0x00, 0x00)), "pad2": flat((0x00, 0xA0, 0xE0)), "nose": flat((0xF0, 0xE0, 0x00)), "tail": flat((0xE0, 0x00, 0xE0)),
}


def main():
    names = list(STATES)
    img = Image.new("RGBA", (32 * len(names), 32), CLEAR)
    desc = "# BEGIN DMI\nversion = 4.0\n\twidth = 32\n\theight = 32\n"
    for i, name in enumerate(names):
        img.paste(STATES[name], (32 * i, 0))
        desc += f'state = "{name}"\n\tdirs = 1\n\tframes = 1\n'
    info = PngInfo()
    info.add_text("Description", desc + "# END DMI\n", zip=True)
    out = Path(__file__).with_name("tiles.dmi")
    img.save(out, "PNG", pnginfo=info)
    print("wrote", out)


if __name__ == "__main__":
    sys.exit(main())
