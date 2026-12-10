"""Client case remotelate (scenes/remotelate, TG-49): changes on a client 150 ms away (server net.fakelagmin, a
1500 KB/s uplink) while 300 KB of output() text is on its way. New appearances, flicks and animations went on the
same reliable ordered channel as output, browse and winset: a change with a new look waited for the text (in 10 of
10 runs an added overlay and a recolour were not drawn 0.9 s after the command; the client kept the old sprite).
Now interface messages have their own channel (UiChannel). Want every change drawn within 150 ms + 150 ms."""
import time

TILES = {"del": (2, 7), "replace": (4, 7), "state": (6, 7), "overlay": (8, 7), "door": (2, 3), "pickup": (4, 3),
         "recolour": (6, 3)}
LAG_MS = 150
LIMIT_MS = LAG_MS + 150


def tile_box(x, y, w, h):
    """Pixels of a tile of the 9x9 map (288 px, letterboxed into the window), less a margin"""
    s = h / 288
    ox = (w - 288 * s) / 2
    x0, y0, m = ox + (x - 1) * 32 * s, (9 - y) * 32 * s, 4 * s
    return int(x0 + m), int(y0 + m), int(x0 + 32 * s - m), int(y0 + 32 * s - m)


def first_change(dump):
    """{kind: ms of the first frame where the tile changed, or None}"""
    import numpy as np
    from PIL import Image
    files = sorted(dump.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    imgs = [np.asarray(Image.open(f).convert("RGB"), dtype=np.int16) for f in files]
    times = [float(f.stem.split("_")[1]) for f in files]
    h, w = imgs[0].shape[:2]
    out = {}
    for kind, (x, y) in TILES.items():
        x0, y0, x1, y1 = tile_box(x, y, w, h)
        ref = imgs[0][y0:y1, x0:x1]
        out[kind] = next((ms for ms, im in zip(times, imgs)
                          if (np.abs(im[y0:y1, x0:x1] - ref).max(axis=2) > 24).mean() > 0.3), None)
    return out


def run_remotelate(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar,
        "--server-cvar", f"net.fakelagmin={LAG_MS / 1000}", "--server-cvar", "net.fakebandwidth=1500")
    p.wait_ready()
    fails = []
    for run in range(2):
        p.command("prep")
        time.sleep(1.5)  # the prep's objs reach the client 150 ms away; the film's first frame is the reference
        p.command("big 300")
        p.framedump(90, 90, "go")
        got = first_change(p.dir / "framedump")
        print(f"  {case}: run {run + 1}: ms from the command: {got}")
        late = {k: v for k, v in got.items() if v is None or v > LIMIT_MS}
        if late:
            fails.append(f"{case}: run {run + 1}: drawn later than {LIMIT_MS} ms (None: not in the 0.9 s film): {late}")
    return fails
