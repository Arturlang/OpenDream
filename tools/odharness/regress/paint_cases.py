"""Client case of colour filters in a colour space (TG-50: /tg/ spraycan on a light fixture broke the lighting).

hslleak: scenes/hslleak. A colour filter with space HSL (tg's color_transition_filter) set the colour shader's
    colorSpace; OD's plain colour-matrix pass never set it, so colour-matrix sprites drawn after it (tg's lighting
    objects) were read as HSL. Each tile's colour must be BYOND's (scenes/hslleak/byond.png): the painted tile
    780808, the late matrix tile 8040bf, the first matrix tile 40bf80; after verb "recolor" both matrix tiles 999999.
"""
import time

from PIL import Image

WANT = {(3, 5): (0x78, 0x08, 0x08), (5, 5): (0x80, 0x40, 0xbf), (7, 5): (0x40, 0xbf, 0x80)}
WANT_RECOLOR = {(3, 5): (0x78, 0x08, 0x08), (5, 5): (0x99, 0x99, 0x99), (7, 5): (0x99, 0x99, 0x99)}


def run_hslleak(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    dump_dir = p.dir / "framedump"

    def sample():
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        frames = sorted(dump_dir.glob("*.png"))
        if not frames:
            return None
        im = Image.open(frames[-1]).convert("RGB")
        x0, y0 = (im.width - 288) // 2, (im.height - 288) // 2
        return {k: im.getpixel((x0 + (k[0] - 1) * 32 + 16, y0 + (9 - k[1]) * 32 + 16)) for k in WANT}

    def wait_for(want, secs):
        deadline, got = time.time() + secs, None
        while time.time() < deadline:
            got = sample()
            if got and all(max(abs(a - b) for a, b in zip(got[k], want[k])) <= 3 for k in want):
                return None
            time.sleep(0.1)
        return got

    fails = []
    try:
        p.wait_ready()
        got = wait_for(WANT, 5)  # the late tile comes 1 s after the join
        if got:
            fails.append(f"{case}: start: " + ", ".join(f"{k[0]},{k[1]} {'%02x%02x%02x' % got[k]} want {'%02x%02x%02x' % WANT[k]}" for k in WANT))
        p.command("recolor")
        got = wait_for(WANT_RECOLOR, 3)
        if got:
            fails.append(f"{case}: recolor: " + ", ".join(f"{k[0]},{k[1]} {'%02x%02x%02x' % got[k]} want {'%02x%02x%02x' % WANT_RECOLOR[k]}" for k in WANT))
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
