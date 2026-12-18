"""Client case xenoclick (scenes/xenoclick, CLICK-31: TGMC "can't click on xenos, gives you floor"). Four drones
(64x64 TGMC icon, pixel_x -12): A as TGMC (KEEP_TOGETHER, a wound vis_obj), B without vis_contents, C not
KEEP_TOGETHER, D as a TGMC carbon (render_target = ref(src), an emissive blocker overlay drawing it). A pick grid
(probe "pick", every 8 px) over each sprite: each must take at least MIN_HITS points (the drone's body covers 7-8 of
64), the rest the floor; D's points must be B's (the same icon at the same place in its tile). Before the fix D took
none: the copy of its drawn render target had its click area a group margin (128 px) off."""
import time

GRID = 8
# Sprite top-left on screen: tile centre - 16 + pixel_x (-12); bottom at the tile's bottom (view 5, player at 5,8)
XENOS = {"xenoA": (272 - 28, 192 - 64), "xenoB": (240 - 28, 288 - 64), "xenoC": (304 - 28, 288 - 64),
         "xenoD": (112 - 28, 288 - 64)}
MIN_HITS = 5


def grid(p, who, left, top):
    cells = []
    for gy in range(top + 2, top + 64, GRID):
        for gx in range(left + 2, left + 64, GRID):
            n = p.pick(gx, gy).get("name") or "-"
            cells.append(n == who)
    return cells


def run_xenoclick(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe")
    odh("scene", case, 352, 352, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        time.sleep(1.0)  # the icon file and the looks in
        got = {who: grid(p, who, left, top) for who, (left, top) in XENOS.items()}
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    counts = {who: sum(cells) for who, cells in got.items()}
    print(f"  {case}: points over each xeno's sprite that take it: {counts}")
    fails = []
    for who, n in counts.items():
        if n < MIN_HITS:
            fails.append(f"{case}: {who} took {n} of {len(got[who])} points of its sprite (want at least {MIN_HITS}: "
                         f"clicks went to the floor)")
    differ = sum(1 for b, d in zip(got["xenoB"], got["xenoD"]) if b != d)
    if differ:
        fails.append(f"{case}: xenoD (a drawn render target) takes clicks at other points than xenoB: {differ} of "
                     f"{len(got['xenoB'])} differ")
    return fails
