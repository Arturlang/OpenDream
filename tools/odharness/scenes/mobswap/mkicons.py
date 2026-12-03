"""Make the mobswap scene's icon files: o01.dmi .. o16.dmi, each about 400 KB (noise states, as a big clothing
sheet), with a first state "sNN" that is a bar at its own height. Not kept in git; the client case makes them.

    python -I mkicons.py
"""
import os, random, struct, zlib

HERE = os.path.dirname(os.path.abspath(__file__))
COUNT, TILE, COLS, ROWS = 16, 32, 10, 10


def chunk(kind, data):
    c = kind + data
    return struct.pack(">I", len(data)) + c + struct.pack(">I", zlib.crc32(c) & 0xFFFFFFFF)


def make(n):
    rnd = random.Random(n)
    width, height = TILE * COLS, TILE * ROWS
    rows = []
    for y in range(height):
        row = bytearray(rnd.randbytes(width * 4))
        if y < TILE:
            # State 1: a 2 px bar at height 2n, the rest clear
            bar = y in (2 * n - 2, 2 * n - 1)
            row[:TILE * 4] = (bytes([255, 16 * n - 1, 0, 255]) if bar else bytes(4)) * TILE
        rows.append(bytes([0]) + bytes(row))
    desc = f"# BEGIN DMI\nversion = 4.0\n\twidth = {TILE}\n\theight = {TILE}\n"
    for i in range(COLS * ROWS):
        name = f"s{n:02}" if i == 0 else f"noise{i}"
        desc += f'state = "{name}"\n\tdirs = 1\n\tframes = 1\n'
    desc += "# END DMI\n"
    png = b"\x89PNG\r\n\x1a\n"
    png += chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
    png += chunk(b"zTXt", b"Description\x00\x00" + zlib.compress(desc.encode()))
    png += chunk(b"IDAT", zlib.compress(b"".join(rows), 1))
    png += chunk(b"IEND", b"")
    with open(os.path.join(HERE, f"o{n:02}.dmi"), "wb") as f:
        f.write(png)


if __name__ == "__main__":
    for n in range(1, COUNT + 1):
        make(n)
    print(f"wrote {COUNT} icon files")
