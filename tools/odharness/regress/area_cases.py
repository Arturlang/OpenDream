"""Client case of area appearances (TG-47 /tg/ weather, TG-51 /tg/ base lighting of space).

areaweather: scenes/areaweather. BYOND draws an area's appearance (its icon, its overlays on any plane) on each turf
    of the area; OD drew no area at all. The colour of each tile (middle and bottom-left corner) must be BYOND's
    (scenes/areaweather/byond_start.json, byond_after.json: shots of `odh.py scene areaweather --by-only`, -D AFTER).
"""
import json, time
from pathlib import Path

from PIL import Image

SCENE = Path(__file__).resolve().parent.parent / "scenes" / "areaweather"


def _load(name):
    raw = json.loads((SCENE / name).read_text("utf-8"))
    return {tuple(map(int, k.split(","))): v for k, v in raw.items()}


def _diff(got, want, storm):
    """Tiles that differ from BYOND. On the storm columns (x 4-6, storm on) green may differ: the storm icon has two
    frames (BYOND's shot has frame 1)."""
    bad = []
    for key, w in want.items():
        g = got[key]
        for part in ("m", "c"):
            for ch in range(3):
                tol = 0x22 if storm and 4 <= key[0] <= 6 and ch == 1 else 3
                if abs(g[part][ch] - w[part][ch]) > tol:
                    bad.append(f"{key[0]},{key[1]}{part} {'%02x%02x%02x' % tuple(g[part])} want {'%02x%02x%02x' % tuple(w[part])}")
                    break
    return bad


def run_areaweather(case, golden, odh, Probe, ProbeError):
    from client import scene_module
    measure = scene_module("areaweather", "measure")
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
        im = Image.open(frames[-1])
        # The frame dump is the map control; the 288x288 map (zoom 1) is in its middle
        return measure.sample(im, (im.width - 288) // 2, (im.height - 288) // 2)

    def wait_for(want, storm, secs):
        deadline, bad = time.time() + secs, ["no frame"]
        while time.time() < deadline:
            got = sample()
            if got:
                bad = _diff(got, want, storm)
                if not bad:
                    return []
            time.sleep(0.1)
        return bad

    fails = []
    try:
        p.wait_ready()
        # The storm overlays come 1 s after the join (spawn(10))
        bad = wait_for(_load("byond_start.json"), True, 6)
        if bad:
            fails.append(f"{case}: start: {len(bad)} tiles differ from BYOND: " + "; ".join(bad[:8]))
        st = p.send("status")
        print(f"  {case}: area sprites a frame {st.get('area_sprites')}")
        for verb in ("move", "star", "storm-off"):
            p.command(verb)
        bad = wait_for(_load("byond_after.json"), False, 4)
        if bad:
            fails.append(f"{case}: after move, star, storm-off: {len(bad)} tiles differ from BYOND: " + "; ".join(bad[:8]))
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
