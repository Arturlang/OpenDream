"""Client case stateguard (scenes/stateguard, NET-46). An exception in one entity's component state handler made the
engine ask for a full state; the server's entity budget (1024 a tick) cut it and the client deleted every entity it
lacked: the whole view emptied and filled again (the 12-16 "level change lag"). The probe's statethrow switch makes
the blinker's sprite states throw: once, then for 4 s. Wanted: no other entity deleted (the client's sprites removed,
its entity count), the picture the same (frames, the blinker's tile left out), the blinker back once the switch is
off, and not a flood of requests (the engine's re-send counts, where the client has them)."""
import time

import numpy as np
from PIL import Image

BLINKER = (688, 656)  # map point of the blinker (31,30)


def run_stateguard(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe")
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    dump = p.dir / "framedump"
    fails = []

    def frame():
        for f in dump.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        got = sorted(dump.glob("*.png"))
        return np.asarray(Image.open(got[-1]).convert("RGB")).astype(np.int16) if got else None

    def watch(seconds):
        """The fewest entities and the counts at the end, sampled each probe turn"""
        least, last = None, None
        end = time.time() + seconds
        while time.time() < end:
            last = p.send("statethrow")
            least = last["entities"] if least is None else min(least, last["entities"])
        return least, last

    try:
        p.wait_ready()
        # All 3,600 objs in (the budget lets in 1024 a tick)
        before = None
        for _ in range(40):
            time.sleep(0.25)
            got = p.send("statethrow")
            if before and got["entities"] == before["entities"] and got["entities"] > 1500:
                break
            before = got
        hit = p.pick(*BLINKER).get("atom") or ""
        if not hit.startswith("entity:"):
            return [f"{case}: no blinker at {BLINKER}: {hit!r}"]
        net = int(hit.split(":")[1])
        print(f"  {case}: blinker {net}, {before['entities']} entities")
        pic0 = frame()

        p.send("statethrow", net, 1)
        least1, after1 = watch(3.0)
        p.send("statethrow", net, -1)
        least2, after2 = watch(4.0)
        p.send("statethrow", 0, 0)
        time.sleep(0.5)
        back = None
        for _ in range(40):
            back = p.pick(*BLINKER).get("atom") or ""
            if back == hit:
                break
            time.sleep(0.25)
        time.sleep(1.0)
        least3, after3 = watch(1.0)
        pic1 = frame()

        # A full state asked by the engine itself (a missing entity): the budget cuts it; the client keeps the rest
        full0 = p.send("statethrow")
        p.send("statethrow", "full")
        least4, full1 = watch(3.0)
        print(f"  {case}: full state: entities least {least4}, cut {full1.get('full_cut', 0) - full0.get('full_cut', 0)}, "
              f"deleted {full1.get('full_deleted', 0) - full0.get('full_deleted', 0)}, sprites removed "
              f"{full1['sprites_removed'] - full0['sprites_removed']}")
        if least4 < full0["entities"] - 3 or full1["sprites_removed"] - full0["sprites_removed"] > 3:
            fails.append(f"{case}: a full state: entities {full0['entities']} down to {least4}, "
                         f"{full1['sprites_removed'] - full0['sprites_removed']} sprites removed")

        removed = after3["sprites_removed"] - before["sprites_removed"]
        least = min(least1, least2, least3)
        print(f"  {case}: thrown {after3['thrown']}, sprites removed {removed}, entities {before['entities']} -> "
              f"least {least} -> {after3['entities']}; counts {after3}")
        # The blinker itself may go and come back (a new entity is deleted until it is sent again)
        if removed > 3:
            fails.append(f"{case}: {removed} sprites removed (entities deleted) after one entity's state threw")
        if least < before["entities"] - 3:
            fails.append(f"{case}: the client's entities went from {before['entities']} down to {least}")
        if back != hit:
            fails.append(f"{case}: the blinker is not back after the switch went off: {back!r}")
        asked = after3.get("resends_asked")
        if asked is not None and asked > 6:
            fails.append(f"{case}: {asked} re-sends asked for one entity in 7 s (no flood wanted)")
        if after3.get("full_requests", 0) > 0:
            fails.append(f"{case}: {after3['full_requests']} full states asked")
        if pic0 is not None and pic1 is not None and pic0.shape == pic1.shape:
            diff = np.abs(pic0 - pic1).max(axis=2) > 24
            # The blinker's tile (it changes colour each tick) left out: in window pixels, the map 1312 px on 480
            h, w = diff.shape
            s = min(w, h) / 1312
            ox, oy = (w - 1312 * s) / 2, (h - 1312 * s) / 2
            bx, by = int(ox + (BLINKER[0] - 16) * s), int(oy + (BLINKER[1] - 16) * s)
            diff[max(0, by - 2):by + int(32 * s) + 3, max(0, bx - 2):bx + int(32 * s) + 3] = False
            if diff.sum() > 20:
                fails.append(f"{case}: the picture changed: {int(diff.sum())} pixels")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
