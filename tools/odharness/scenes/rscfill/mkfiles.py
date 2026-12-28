"""Makes the rscfill scene's files: a001.dmi .. a150.dmi (2-3 KB each), b01.dmi .. b12.dmi (about 400 KB each),
near.dmi and beep.wav. They aren't in git, the client case makes them.

    python -I mkfiles.py
"""
import os, random, struct, zlib

HERE = os.path.dirname(os.path.abspath(__file__))
TILE = 32


def chunk(kind, data):
    c = kind + data
    return struct.pack(">I", len(data)) + c + struct.pack(">I", zlib.crc32(c) & 0xFFFFFFFF)


def icon(name, seed, cols, rows, noise_rows=None):
    rnd = random.Random(seed)
    width, height = TILE * cols, TILE * rows
    noisy = height if noise_rows is None else noise_rows
    lines = []
    for y in range(height):
        row = rnd.randbytes(width * 3) if y < noisy else bytes([seed % 256, 90, 200]) * width
        lines.append(b"\0" + b"".join(row[x * 3:x * 3 + 3] + b"\xff" for x in range(width)))
    desc = f"# BEGIN DMI\nversion = 4.0\n\twidth = {TILE}\n\theight = {TILE}\n"
    desc += "".join(f'state = "s{i}"\n\tdirs = 1\n\tframes = 1\n' for i in range(cols * rows)) + "# END DMI\n"
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
    png += chunk(b"zTXt", b"Description\0\0" + zlib.compress(desc.encode()))
    png += chunk(b"IDAT", zlib.compress(b"".join(lines), 1)) + chunk(b"IEND", b"")
    with open(os.path.join(HERE, name), "wb") as f:
        f.write(png)


if __name__ == "__main__":
    for n in range(1, 151):
        icon(f"a{n:03}.dmi", n, 1, 1, 20)
    for n in range(1, 13):
        icon(f"b{n:02}.dmi", 1000 + n, 10, 13)
    icon("near.dmi", 1, 1, 1, 0)
    samples = b"".join(struct.pack("<h", 3000 if i // 20 % 2 else -3000) for i in range(1600))
    with open(os.path.join(HERE, "beep.wav"), "wb") as f:
        f.write(b"RIFF" + struct.pack("<I", 36 + len(samples)) + b"WAVEfmt " +
                struct.pack("<IHHIIHH", 16, 1, 1, 8000, 16000, 2, 16) + b"data" + struct.pack("<I", len(samples)) + samples)
