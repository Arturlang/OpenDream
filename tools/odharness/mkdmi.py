"""Write a DMI (a PNG plus the BYOND zTXt "Description" chunk) of solid-colour states.

  python -I mkdmi.py out.dmi WxH state=#RRGGBB[AA] [state2=#...] [anim=#RRGGBB/#RRGGBB/...]

Each state has one direction. A state with colours split by "/" is animated: one frame a colour, 1 tick (0.1 s)
each, looped. Frames are laid out left to right. A name that ends in "!m" is the movement state of that name.
"""
import struct, sys, zlib


def chunk(kind, data):
    c = kind + data
    return struct.pack(">I", len(data)) + c + struct.pack(">I", zlib.crc32(c) & 0xFFFFFFFF)


def write_dmi(path, w, h, states):
    """states: [(name, colour or [colours])]"""
    states = [(n, c if isinstance(c, list) else [c]) for n, c in states]
    frames = [c for _, cs in states for c in cs]
    width = w * len(frames)
    rows = []
    for y in range(h):
        row = bytearray([0])
        for r, g, b, a in frames:
            row += bytes([r, g, b, a]) * w
        rows.append(bytes(row))
    desc = "# BEGIN DMI\nversion = 4.0\n" + f"\twidth = {w}\n\theight = {h}\n"
    for name, cs in states:
        # "name!m": the movement state of "name" (shown while the atom glides)
        movement = name.endswith("!m")
        desc += f'state = "{name[:-2] if movement else name}"\n\tdirs = 1\n\tframes = {len(cs)}\n'
        if len(cs) > 1:
            desc += "\tdelay = " + ",".join("1" for _ in cs) + "\n"
        if movement:
            desc += "\tmovement = 1\n"
    desc += "# END DMI\n"
    png = b"\x89PNG\r\n\x1a\n"
    png += chunk(b"IHDR", struct.pack(">IIBBBBB", width, h, 8, 6, 0, 0, 0))
    png += chunk(b"zTXt", b"Description\x00\x00" + zlib.compress(desc.encode()))
    png += chunk(b"IDAT", zlib.compress(b"".join(rows)))
    png += chunk(b"IEND", b"")
    open(path, "wb").write(png)


def parse_color(c):
    c = c.lstrip("#")
    if len(c) == 6:
        c += "ff"
    return tuple(int(c[i:i + 2], 16) for i in (0, 2, 4, 6))


if __name__ == "__main__":
    out, size, *specs = sys.argv[1:]
    w, h = map(int, size.lower().split("x"))
    states = []
    for s in specs:
        name, colours = s.split("=")
        cs = [parse_color(c) for c in colours.split("/")]
        states.append((name, cs if len(cs) > 1 else cs[0]))
    write_dmi(out, w, h, states)
    print(f"wrote {out}: {len(specs)} states at {w}x{h}")
