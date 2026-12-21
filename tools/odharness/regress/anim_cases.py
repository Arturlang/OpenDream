"""Client cases of icon animation found in a /tg/ playtest.

moveonly: scenes/moveonly. /tg/ bolas have their icon state only as a movement state (movement = 1, 4 frames).
    BYOND (film of the scene): at rest it draws the first frame, still; while gliding it animates. OD drew the
    animation at rest too (the bola on the floor kept spinning).
"""
import importlib.util
import sys
from pathlib import Path

SCENES = Path(__file__).resolve().parent.parent / "scenes"


def scene_module(scene, name):
    key = f"scene_{scene}_{name}"
    if key not in sys.modules:
        spec = importlib.util.spec_from_file_location(key, SCENES / scene / f"{name}.py")
        mod = importlib.util.module_from_spec(spec)
        sys.modules[key] = mod
        spec.loader.exec_module(mod)
    return sys.modules[key]


def run_moveonly(case, golden, odh, Probe, ProbeError):
    measure = scene_module("moveonly", "measure")
    p = Probe("odprobe")
    odh("scene", "moveonly", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.framedump(240, 240)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    rows = measure.runs(p.dir / "framedump")
    rest = "".join(sorted({k[0] for k, _, _ in rows}))
    mover = "".join(sorted({k[2] for k, _, _ in rows}))
    print(f"  {case}: resting obj drew {rest}, mover drew {mover} ({len(rows)} runs)")
    fails = []
    if rest != "R":
        fails.append(f"{case}: the resting movement-only state drew {rest}, want its first frame only (R, BYOND)")
    if not set(mover) - {"R", "."}:
        fails.append(f"{case}: the mover never showed a later frame of the movement state (it must animate)")
    return fails


def run_rtanim(case, golden, odh, Probe, ProbeError):
    """scenes/rtanim: /tg/ hologram (alpha mask filter whose render source is an overlay with an animated scan line
    state, 4 bands) and /tg/ eyelids (a vis_contents obj in a render target, blinking by a looping animate(), shown by
    an overlay's render_source; with and without KEEP_TOGETHER). BYOND (film, scenes/rtanim/measure.py): the band
    moves each 200 ms, red comes and goes each 500 ms. OD kept the hologram's filtered image: one band forever."""
    measure = scene_module("rtanim", "measure")
    p = Probe("odprobe")
    odh("scene", "rtanim", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.framedump(150, 150)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    rows = measure.runs(p.dir / "framedump")
    bands = "".join(sorted({k[0] for k, _, _ in rows}))
    kt = "".join(sorted({k[1] for k, _, _ in rows}))
    flat = "".join(sorted({k[2] for k, _, _ in rows}))
    kt_bands = "".join(sorted({k[3] for k, _, _ in rows}))
    ray = "".join(sorted({k[4] for k, _, _ in rows}))
    print(f"  {case}: hologram bands {bands} (KEEP_TOGETHER {kt_bands}), holoray {ray}, eyes {kt} (KEEP_TOGETHER) "
          f"{flat} (plain), {len(rows)} runs")
    fails = []
    for name, got in (("plain hologram", bands), ("KEEP_TOGETHER hologram", kt_bands), ("holoray", ray)):
        if got != "0123":
            fails.append(f"{case}: the {name} showed bands {got}, want all of 0123 (the scan line animates)")
    for name, got in (("KEEP_TOGETHER", kt), ("plain", flat)):
        if got != "BR":
            fails.append(f"{case}: the {name} eyes showed {got}, want blue and red (the eyelid blinks)")
    return fails
