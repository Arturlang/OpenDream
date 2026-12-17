"""ANIM-29: a thrown item that spins (scenes/throwspin)."""
import numpy as np
from PIL import Image


def run_throwspin(case, golden, odh, Probe, ProbeError, client_log):
    """scenes/throwspin: /tg/'s throw (SpinAnimation(5, 1): three 120 degree transform steps, ANIMATION_PARALLEL, and a
    step each tick with its glide). The item must be drawn in every frame of two tosses (green pixels in each dumped
    frame), and no game state may fail on the client. Before: the item's state of the first step came while it
    animated; the client's same-look test took the id of the animated look (it has none) and threw, the state apply
    failed, the client asked for a full state and made every entity again: the item was not drawn for about 100 ms
    and its spin was gone."""
    p = Probe("odprobe", timeout=30)
    odh("scene", case, 560, 330, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.framewatch(20)
        log = client_log()
        start = log.stat().st_size if log.exists() else 0
        for toss in range(2):
            d = p.dir / "framedump"
            for f in d.glob("*.png"):
                f.unlink()
            p.framedump(90, 90, "toss 2")
            files = sorted(d.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
            missing = []
            for f in files:
                img = np.asarray(Image.open(f).convert("RGB"), dtype=np.int16)
                green = (img[:, :, 1] > 150) & (img[:, :, 0] < 100) & (img[:, :, 2] < 100)
                if not green.any():
                    missing.append(f.stem)
            print(f"  {case}: toss {toss}: {len(files)} frames kept, item missing in {missing}")
            if missing:
                fails.append(f"{case}: toss {toss}: the item is not drawn in frames {missing}")
        with open(log, "rb") as f:
            f.seek(start)
            text = f.read().decode("utf-8", "replace")
        if "Requesting full server state" in text or "Caught exception while applying entity state" in text:
            fails.append(f"{case}: a game state failed on the client (full state asked for)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
