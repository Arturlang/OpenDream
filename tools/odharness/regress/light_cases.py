"""Client case of engine lighting (PERF-11, option B), the proof scene scenes/enginelight.

enginelight: the scene twice, /tg/'s lighting plane filled by lighting objects (tg's corner maths in DM) and by the
    engine (-D ENGINE: od_set_light, od_light_plane). The same frame of each step must match by pixels: max channel
    difference and pixels off by more than 2 (of 255). Steps: plain; nv (night vision cutoff 10, colours 10,25,10);
    lampoff (the white lamp's light removed: a run-time change); lampon. Engine run: the probe's light_builds grows at
    lampoff (the field is built again) and light_sources is 4 then 5. The base lit corner has no lighting objects (as a
    tg area without static lighting): the engine run marks the other turfs with od_light_tile (ENGINELIGHT_DEFINES=NOMASK
    leaves that out: the blue light spills into the corner, max 18, 1722 px over 2).
Numbers: out/enginelight/metrics.txt; frames out/enginelight/<mode>_<step>.png, diff_<step>.png.
"""
import os
import time
from pathlib import Path

import numpy as np
from PIL import Image

OUT = Path(__file__).resolve().parent.parent / "out" / "enginelight"
STEPS = (("plain", None), ("nv", "nv"), ("lampoff", "lampoff"), ("lampon", "lampon"))
MAX_DIFF = 3      # of 255, any channel
MAX_OFF_SHARE = 0.002  # pixels off by more than 2


def settled(p, timeout=6.0):
    """A frame dump that equals the one before (the change has arrived and is drawn)"""
    dump_dir = p.dir / "framedump"
    last, deadline = None, time.time() + timeout
    while time.time() < deadline:
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        frames = sorted(dump_dir.glob("*.png"))
        if frames:
            img = np.asarray(Image.open(frames[-1]).convert("RGB")).astype(np.int16)
            if last is not None and last.shape == img.shape and np.array_equal(last, img):
                return img
            last = img
        time.sleep(0.3)
    return last


def run_mode(case, odh, Probe, ProbeError, engine, fails):
    p = Probe("odprobe", timeout=10)
    defines = ["-D", "ENGINE"] if engine else []
    # ENGINELIGHT_DEFINES=NOMASK (comma list): extra defines of the engine run, to see a part fail by hand
    for d in (os.environ.get("ENGINELIGHT_DEFINES", "").split(",") if engine else []):
        if d:
            defines += ["-D", d]
    odh("scene", "enginelight", 520, 540, "--od-only", "--wait", 0, *defines, "--cvar", p.cvar)
    shots, status = {}, []
    try:
        p.wait_ready()
        for name, verb in STEPS:
            builds = p.send("status").get("light_builds", 0)
            if verb:
                p.command(verb)
                time.sleep(0.4)
            shots[name] = settled(p)
            st = p.send("status")
            status.append((name, builds, st.get("light_builds"), st.get("light_sources"), st.get("light_build_ms"),
                           st.get("light_check_ms")))
    except ProbeError as e:
        fails.append(f"{case}: {'engine' if engine else 'dm'}: probe: {e}")
    return shots, status


def run_enginelight(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    fails, lines = [], []
    dm, _ = run_mode(case, odh, Probe, ProbeError, False, fails)
    eng, status = run_mode(case, odh, Probe, ProbeError, True, fails)
    for name, _ in STEPS:
        a, b = dm.get(name), eng.get(name)
        if a is None or b is None or a.shape != b.shape:
            fails.append(f"{case}: {name}: no frame to compare")
            continue
        Image.fromarray(a.astype(np.uint8)).save(OUT / f"dm_{name}.png")
        Image.fromarray(b.astype(np.uint8)).save(OUT / f"engine_{name}.png")
        d = np.abs(a - b).max(axis=2)
        Image.fromarray(np.clip(d * 16, 0, 255).astype(np.uint8)).save(OUT / f"diff_{name}.png")
        worst, off = int(d.max()), float((d > 2).mean())
        line = f"{name}: max {worst}, mean {d.mean():.3f}, over 2: {off * 100:.3f}% ({int((d > 2).sum())} px)"
        lines.append(line)
        print(f"  {case}: {line}")
        if worst > MAX_DIFF or off > MAX_OFF_SHARE:
            fails.append(f"{case}: {name}: engine light differs from lighting objects: {line}")
        if name != "plain" and np.array_equal(dm.get("plain"), a):
            fails.append(f"{case}: {name}: the step changed nothing (scene)")
    for name, before, after, sources, build_ms, check_ms in status:
        line = f"engine {name}: builds {before} -> {after}, sources {sources}, build {build_ms} ms, check {check_ms} ms"
        lines.append(line)
        print(f"  {case}: {line}")
    by = {s[0]: s for s in status}
    if "lampoff" in by and not (by["lampoff"][2] or 0) > (by["lampoff"][1] or 0):
        fails.append(f"{case}: lampoff built no new light field")
    if "plain" in by and by["plain"][3] != 5:
        fails.append(f"{case}: plain: {by['plain'][3]} sources, the scene has 5")
    if "lampoff" in by and by["lampoff"][3] != 4:
        fails.append(f"{case}: lampoff: {by['lampoff'][3]} sources, want 4")
    (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    return fails
