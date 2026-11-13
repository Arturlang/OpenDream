"""Write dirs.dmi: one 32x32 state "d" with 4 dirs, a solid colour per dir (S red, N green, E blue, W yellow)."""
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import mkdmi  # noqa: E402

COLOURS = [(255, 0, 0, 255), (0, 255, 0, 255), (0, 0, 255, 255), (255, 255, 0, 255)]  # S N E W, BYOND frame order
states = [(f"_{i}", c) for i, c in enumerate(COLOURS)]
out = Path(__file__).with_name("dirs.dmi")
mkdmi.write_dmi(str(out), 32, 32, states)
# One state with 4 dirs instead of 4 states
data = out.read_bytes()
start = data.index(b"zTXt")
desc = ('# BEGIN DMI\nversion = 4.0\n\twidth = 32\n\theight = 32\nstate = "d"\n\tdirs = 4\n\tframes = 1\n# END DMI\n')
import struct, zlib  # noqa: E402
length = struct.unpack(">I", data[start - 4:start])[0]
chunk_end = start + 4 + length + 4
payload = b"Description\x00\x00" + zlib.compress(desc.encode())
chunk = b"zTXt" + payload
new = data[:start - 4] + struct.pack(">I", len(payload)) + chunk + struct.pack(">I", zlib.crc32(chunk) & 0xFFFFFFFF) + data[chunk_end:]
out.write_bytes(new)
print("wrote", out)
