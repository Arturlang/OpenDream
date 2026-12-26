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


def run_statusmarquee(case, golden, odh, Probe, ProbeError):
    """scenes/statusmarquee: /tg/ status display marquee (maptext 600 px wide, maptext_x looped by animate(), an alpha
    mask filter with the display's screen icon, tg's style "font:12pt 'TinyUnicode'text-align:right"). BYOND (film,
    scenes/statusmarquee/measure.py): TinyUnicode, in the screen box only (green outside it 3 % of inside, the box
    edge), sliding left. OD put the mask in the middle of the 600 px text (no text at all; with no filter the text ran
    across the map) and did not read the font shorthand (default font, wider: tg's loop jump was off)."""
    measure = scene_module("statusmarquee", "measure")
    p = Probe("odprobe")
    odh("scene", "statusmarquee", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.framedump(120, 120)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    rows = measure.rows(p.dir / "framedump")
    inside = sum(r[1] for r in rows)
    outside = sum(r[2] for r in rows)
    shown = sum(1 for r in rows if r[1] > 10)
    heights = [r[5] for r in rows if r[5] is not None]
    height = max(heights) if heights else None
    print(f"  {case}: {len(rows)} kept frames, text in the box in {shown}; green in {inside}, out {outside}; "
          f"text height {height} icon px")
    fails = []
    if shown < 0.7 * len(rows):
        fails.append(f"{case}: the text shows in the screen box in {shown} of {len(rows)} frames, want most")
    if outside > 0.15 * max(1, inside):
        fails.append(f"{case}: green outside the screen box {outside}, inside {inside} (BYOND: about 3 %)")
    if height is None or height > 6.5:
        fails.append(f"{case}: text {height} icon px high, want TinyUnicode 12pt from the font shorthand (BYOND 5.3)")
    if len(rows) < 10:
        fails.append(f"{case}: only {len(rows)} different frames: the text does not move")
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
    for name, i in (("eyelid-in-organ", 6), ("late", 7), ("far, moved into view", 8)):
        # "." before the late ones come into view
        got = "".join(sorted({k[i] for k, _, _ in rows} - {"."}))
        if got != "BR":
            fails.append(f"{case}: the {name} eyes showed {got}, want blue and red (the eyelid blinks)")
    turned = "".join(sorted({k[5] for k, _, _ in rows}))
    print(f"  {case}: turned eyes showed {turned}")
    if set(turned) - {"B", "Y", "M"} or not set(turned) & {"Y", "M"}:
        fails.append(f"{case}: the turned eyes showed {turned}, want blue and the east or west lid (Y, M) only")
    return fails


def run_animlook(case, golden, odh, Probe, ProbeError):
    """scenes/animlook: animate(O, appearance = look). According to the DM reference the icon state changes when the step
    starts, and the colour and pixel_x blend over it."""
    measure = scene_module("animlook", "measure")
    p = Probe("odprobe")
    odh("scene", "animlook", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.framedump(200, 100)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    pairs = measure.pairs(p.dir / "framedump")
    middle = [q for q in pairs if 0.1 < q[0] < 0.9]
    print(f"  {case}: seen in {len(pairs)} frames, {len(middle)} on the way")
    if len(middle) < 5:
        return [f"{case}: the obj was seen on its way in {len(middle)} frames, want 5 or more"]
    off = [q for q in middle if abs(q[0] + q[1] - 1) > 0.08]
    if off:
        return [f"{case}: place and red do not blend together: {off[:5]}"]
    return []
