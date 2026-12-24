"""The client's picture once it stands still, in one frame dump where that is enough."""
import math, time

import numpy as np
from PIL import Image

LEAD_S = 0.25  # a command just sent needs a server tick and a frame to show: watched before the still time counts


def still(p, gap, timeout=6.0, lead=LEAD_S):
    """The frame (int16 RGB array) that every drawn frame of the last gap seconds repeats, else the last frame after
    timeout seconds; None with no frame"""
    dump, end = p.dir / "framedump", time.time() + timeout
    img = None
    while True:
        ms = getattr(p, "frame_ms", 50.0)
        n = min(150, max(3, math.ceil((gap + lead) * 1000 / ms) + 1))
        p.framedump(n, n)
        rows = [ln.split() for ln in (dump / "index.txt").read_text("utf-8").splitlines()]
        times = [float(r[1]) for r in rows]
        if len(times) > 1 and times[-1] > times[0]:
            p.frame_ms = max(1.0, (times[-1] - times[0]) / (len(times) - 1))
        changed = max((float(r[1]) for r in rows if r[2] != "same"), default=0.0)
        frames = sorted(dump.glob("*.png"))
        if frames:
            img = np.asarray(Image.open(frames[-1]).convert("RGB")).astype(np.int16)
            if times[-1] - changed >= gap * 1000:
                return img
        if time.time() >= end:
            return img
