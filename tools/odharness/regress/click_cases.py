"""Client case xenoclick (scenes/xenoclick, CLICK-31: TGMC "can't click on xenos, gives you floor"). Four drones
(64x64 TGMC icon, pixel_x -12): A as TGMC (KEEP_TOGETHER, a wound vis_obj), B without vis_contents, C not
KEEP_TOGETHER, D as a TGMC carbon (render_target = ref(src), an emissive blocker overlay drawing it). A pick grid
(probe "pick", every 8 px) over each sprite: each must take at least MIN_HITS points (the drone's body covers 7-8 of
64), the rest the floor; D's points must be B's (the same icon at the same place in its tile). Before the fix D took
none: the copy of its drawn render target had its click area a group margin (128 px) off."""
import json
import os
import time
from pathlib import Path

SCENES = Path(__file__).resolve().parent.parent / "scenes"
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


LYING = {"A": (2, 10), "B": (4, 10), "C": (6, 10), "D": (8, 10), "E": (2, 6), "F": (4, 6), "G": (6, 6), "H": (8, 6),
          "I": (2, 8), "J": (8, 8), "K": (4, 12), "L": (6, 12), "M": (8, 12), "N": (2, 4), "O": (10, 10),
          "P": (6, 13)}
LYING_GRID = 3


def run_lyingclick(case, golden, odh, Probe, ProbeError):
    """scenes/lyingclick (CLICK-31: TGMC "zombies when horizontal have weird click hitboxes"). Eight bodies (lying at
    90 / 270 with pixel_y -6, at once and by animate, KEEP_TOGETHER or not, an overlay, scaled, flipped, standing). A
    frame of the map gives where each body is drawn (red); a probe pick grid over each body's 64x64 box: every point
    inside the body (its 3x3 all body) must take the mob, every point clear of it (3x3 none) must not."""
    from PIL import Image, ImageChops
    p = Probe("odprobe")
    # LYINGCLICK_ZOOM: the map's icon-size (48: 1.5x, 64: 2x, 0: stretched) in a larger window
    zoom = os.environ.get("LYINGCLICK_ZOOM")
    size = 900 if zoom is not None else 480
    odh("scene", case, size, size, "--od-only", "--wait", 0, "--cvar", p.cvar)
    dump_dir = p.dir / "framedump"

    def frame():
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        frames = sorted(dump_dir.glob("*.png"))
        return Image.open(frames[-1]).convert("RGB") if frames else None

    try:
        p.wait_ready()
        if zoom is not None:
            p.command(f".winset map.icon-size={zoom}")
        # LYINGCLICK_CVARS: client cvars "name=value,..." (opendream.smooth_rotate=true, opendream.shuttle_camera=1)
        for pair in filter(None, os.environ.get("LYINGCLICK_CVARS", "").split(",")):
            p.set_cvar(*pair.split("=", 1))
        time.sleep(1.0)  # the animations (2 ticks) over
        im = frame()
        if im is None:
            return [f"{case}: no frame"]
        # The map's place and scale in the frame: the box of its floor (#303030; every tile has it)
        floor = Image.new("RGB", im.size, (0x30, 0x30, 0x30))
        box = ImageChops.difference(im, floor).convert("L").point(lambda v: 255 if v < 8 else 0).getbbox()
        # The view's left column is x = 0, off the map: it is black. Use the height and the right edge.
        sy = (box[3] - box[1]) / 352
        sx = sy if zoom != "0" else (box[2] - box[0]) / 320
        ox, oy = box[2] - 352 * sx, box[1]
        print(f"  {case}: map at {ox},{oy} scale {sx:.3f} {sy:.3f} in a {im.width}x{im.height} frame")

        def red(x, y):
            if not (0 <= x < 352 and 0 <= y < 352):
                return False
            r, g, b = im.getpixel((int(ox + (x + 0.5) * sx), int(oy + (y + 0.5) * sy)))
            return r > 150 and g < 110 and b < 110

        result = {}
        for who, (tx, ty) in LYING.items():
            left, top = tx * 32 - 16, (13 - ty) * 32 - 16
            missed, stray, body = [], [], 0
            names = iter(p.pickgrid(left + 1, top + 1, left + 64, top + 64, LYING_GRID))
            for y in range(top + 1, top + 64, LYING_GRID):
                for x in range(left + 1, left + 64, LYING_GRID):
                    hit = next(names, None) == who
                    near = [red(x + dx, y + dy) for dx in (-1, 0, 1) for dy in (-1, 0, 1)]
                    if any(near) and not all(near):
                        continue  # an edge pixel: either is fine
                    if all(near):
                        body += 1
                        if not hit:
                            missed.append((x - left - 16, y - top - 16))
                    elif hit:
                        stray.append((x - left - 16, y - top - 16))
            result[who] = (body, missed, stray)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    fails = []
    for who, (body, missed, stray) in result.items():
        print(f"  {case}: {who}: body points {body}, missed {len(missed)}, off the body but taken {len(stray)}")
        if not body:
            fails.append(f"{case}: {who}: not drawn (no body pixels in its box)")
        if missed or stray:
            fails.append(f"{case}: {who}: {len(missed)} of {body} body points do not take it (e.g. {missed[:3]}), "
                         f"{len(stray)} points off it take it (e.g. {stray[:3]}; px from its tile's corner)")
    return fails


# Known differences from BYOND and how many grid points each can have at most: (kind, BYOND, ours)
KNOWN = {
    "menuparts": {
        # One edge pixel of a turned icon
        ("left", "floor", "lyingbody"): 1},
    "chatclick": {
        # In a KEEP_TOGETHER atom an overlay's text is part of the group's picture
        ("left", "floor", "overlay_group"): 14,
        # BYOND also lists the turf under an image without an icon
        ("menu", "['floor', 'floor']", "['floor']"): 16,
        # BYOND lists screen-only objects if a verb can reach them, but "in view()" can't
        ("menu", "['floor']", "['screen1', 'floor']"): 1, ("menu", "['floor']", "['screen2', 'floor']"): 48,
        ("menu", "['floor']", "['screen_noicon2', 'floor']"): 48},
    "menuplace": {
        ("menu", "['floor']", "['button', 'floor']"): 16, ("menu", "['heldover', 'floor']", "['heldover', 'backdrop', 'floor']"): 15,
        # Same for objects on the level below, seen through a hole
        ("menu", "['hole']", "['below', 'hole']"): 16},
}


# How many points of a mob can differ. Humans turned by 30 degrees have different edge pixels, and BYOND ignores
# displacement filters on the parts of tall and short ones (we use what's drawn)
SLACK = {"humanclick": {"left": 30, "menu": 5}}


def grid_differences(p, golden, case):
    """Compares the probe's clicks and right-click menus with a BYOND grid (golden/client_<case>.json). Returns each pair
    of different answers with its number of points"""
    fails = []
    slack = SLACK.get(case, {})
    for kind, want in golden.items():
        step, rows, names = want["step"], want["rows"], want["names"]
        names = {**names, ".": "floor" if kind == "left" else ["floor"]}
        width, height = len(rows[0]) * step, len(rows) * step
        ask = p.pickgrid if kind == "left" else p.contextgrid
        got = ask(step // 2, step // 2, width, height, step)
        if len(got) != len(rows) * len(rows[0]):
            fails.append(f"{case}: {kind}: {len(got)} answers for {len(rows) * len(rows[0])} points")
            continue
        pairs = {}
        for n, answer in enumerate(got):
            y, x = divmod(n, len(rows[0]))
            wanted = names[rows[y][x]]
            if answer != wanted:
                pairs.setdefault((str(wanted), str(answer)), []).append((x * step + step // 2, y * step + step // 2))
        print(f"  {case}: {kind}: {sum(map(len, pairs.values()))} of {len(got)} points differ")
        fails += [f"{case}: {kind}: {len(at)} points give {g}, BYOND {w}, e.g. {at[0]} to {at[-1]}"
                  for (w, g), at in sorted(pairs.items()) if len(at) > KNOWN.get(case, {}).get((kind, w, g), slack.get(kind, 0))]
    return fails


def run_grid(case, golden, odh, Probe, ProbeError, size=(608, 480)):
    """scenes/<case>: left clicks and right-click menus on a grid of points, compared with a BYOND recording"""
    p = Probe("odprobe")
    odh("scene", case, *size, "--od-only", "--wait", 0, "--cvar", p.cvar)
    want = json.loads((Path(__file__).parent / "golden" / f"client_{case}.json").read_text("utf-8"))
    try:
        p.wait_ready()
        time.sleep(1.0)  # wait for the icons and appearances to load
        return grid_differences(p, want, case)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]


def run_visflags(case, golden, odh, Probe, ProbeError):
    """scenes/visflags: colours and left clicks on a grid of points compared with a BYOND recording, for vis_flags on
    overlays, underlays, images and vis_contents"""
    from PIL import Image
    p = Probe("odprobe")
    odh("scene", case, 624, 519, "--od-only", "--wait", 0, "--cvar", p.cvar)  # the map is 608x480
    want = json.loads((Path(__file__).parent / "golden" / f"client_{case}.json").read_text("utf-8"))
    look = want.pop("look")

    def wrong():
        """{(row, column) of the cell: number of points with a different colour}"""
        p.framedump(1, 1)
        frame = Image.open(sorted((p.dir / "framedump").glob("*.png"))[-1]).convert("RGB")
        if frame.size != (608, 480):
            return {(0, 0): frame.size}
        cells, step = {}, look["step"]
        for r, line in enumerate(look["rows"]):
            for c, letter in enumerate(line):
                x, y = c * step + step // 2, r * step + step // 2
                if "%02x%02x%02x" % frame.getpixel((x, y)) != look["names"][letter]:
                    cell = (480 - y) // 64 + 1, x // 64 + 1
                    cells[cell] = cells.get(cell, 0) + 1
        return cells

    try:
        p.wait_ready()
        end, cells = time.time() + 5, None
        while time.time() < end:
            cells = wrong()
            if not cells:
                break
            time.sleep(0.1)
        print(f"  {case}: {len(cells)} cells have points of another colour")
        return [f"{case}: row {r}, column {c}: {n} points of another colour" for (r, c), n in sorted(cells.items())] + \
            grid_differences(p, want, case)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]


def run_chatlook(case, golden, odh, Probe, ProbeError):
    """scenes/chatlook: stacked runechat on a map stretched 1.74 times, compared with byond.png after the messages have
    moved up. A pixel is wrong if BYOND has no similar one within a pixel of it"""
    import numpy as np
    from PIL import Image
    want = np.asarray(Image.open(SCENES / case / "byond.png").convert("RGB")).astype(int)
    p = Probe("odprobe")
    odh("scene", case, 616, 539, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def alone(a, b):
        pad = np.pad(b, ((1, 1), (1, 1), (0, 0)), mode="edge")
        near = [np.abs(pad[y:y + a.shape[0], x:x + a.shape[1]] - a).max(axis=2) for y in range(3) for x in range(3)]
        return int((np.min(near, axis=0) > 60).sum())

    try:
        p.wait_ready()
        p.command("talk")
        time.sleep(2.2)  # the third message appears at 1.8 s and the first one disappears at 6 s
        end, wrong = time.time() + 2.5, None
        while time.time() < end:
            p.framedump(1, 1)
            files = sorted((p.dir / "framedump").glob("*.png"))
            got = np.asarray(Image.open(files[-1]).convert("RGB")).astype(int) if files else want[:1]
            if got.shape != want.shape:
                return [f"{case}: frame {got.shape[1]}x{got.shape[0]}, want {want.shape[1]}x{want.shape[0]}"]
            wrong = alone(got, want) + alone(want, got)
            if wrong <= 40:
                break
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: {wrong} pixels with nothing like them on BYOND")
    return [f"{case}: {wrong} pixels unlike BYOND's text"] if wrong > 40 else []


# The right-click menu for each tile of scenes/verbrange, x from the left and y from the bottom, with the verbs of each
VERBRANGE = {
    "near, 1 tile away": (6, 5, {"near": ["in oview 1", "in range 2", "in view", "in view 1", "look", "pull"], "floor": ["look"]}),
    "two, 2 tiles away": (7, 5, {"two": ["in range 2", "in view", "look"], "floor": ["look"]}),
    "three, 3 tiles away": (8, 5, {"three": ["in view"]}),
    "plain, 3 tiles away": (5, 8, {}),
    "wide, from 3 tiles away to 1": (2, 5, {"wide": ["in oview 1", "in range 2", "in view", "in view 1", "look", "pull"]}),
    "held": (1, 1, {"held": ["in range 2", "in view", "in view 1", "look"]}),
}


def run_verbrange(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []
    try:
        s = p.wait_ready()
        for label, (x, y, want) in VERBRANGE.items():
            menu = p.context(s["width"] / 2 + (x - 5) * 32, s["height"] / 2 - (y - 5) * 32)
            items = menu.get("items") or []
            got = {name: p.context_item(i).get("verbs") for i, name in enumerate(items)}
            if got != want:
                fails.append(f"{case}: {label}: menu {got}, want {want}")
            p.context_close()
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


# BYOND only lists a turf's verb without "set src" when the player is in a closet on that turf
MENUVERBS_KNOWN = {("hidden", "144,144", "floor"): ["none"]}


def run_menuverbs(case, golden, odh, Probe, ProbeError, prompts_now):
    """Compares every verb in the right-click menu of scenes/menuverbs with BYOND's menu"""
    want = json.loads((Path(__file__).resolve().parent / "golden" / f"client_{case}.json").read_text("utf-8"))
    scene = Path(__file__).resolve().parent.parent / "scenes" / case
    events, hide = scene / "events_od.txt", scene / "hide.txt"
    events.unlink(missing_ok=True)
    hide.unlink(missing_ok=True)
    p = Probe("odprobe")
    odh("scene", case, 288, 288, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []

    def menu(point):
        x, y = (int(v) for v in point.split(","))
        items = p.context(x, y).get("items") or []
        got = {name: p.context_item(i).get("verbs") for i, name in enumerate(items)}
        p.context_close()
        return got

    try:
        p.wait_ready()
        for phase, points in want.items():
            if phase == "hidden":
                hide.write_text("x")
                end = time.time() + 5
                while time.time() < end and "closet" not in menu("144,144"):
                    time.sleep(0.1)
            for point, entries in points.items():
                got = menu(point)
                if list(got) != list(entries):
                    fails.append(f"{case}: {phase} {point}: entries {list(got)}, BYOND {list(entries)}")
                for name, verbs in entries.items():
                    known = MENUVERBS_KNOWN.get((phase, point, name), [])
                    verbs = [v for v in verbs if v not in known]
                    have = got.get(name) or []
                    if have != verbs:
                        fails.append(f"{case}: {phase} {point} {name}: not on BYOND {[v for v in have if v not in verbs]}, "
                                     f"missing {[v for v in verbs if v not in have]}")
        # A verb prompts for an argument the click doesn't provide
        p.context(176, 144)
        verbs = p.context_item(0).get("verbs") or []
        p.keys("{DOWN}{RIGHT}" + "{DOWN}" * verbs.index("takes num") + "{ENTER}")
        end = time.time() + 5
        while time.time() < end and not prompts_now():
            time.sleep(0.05)
        if not prompts_now():
            fails.append(f"{case}: \"takes num\" picked in the menu doesn't ask for its number")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        hide.unlink(missing_ok=True)
    return fails
