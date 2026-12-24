"""shuttleheight (scenes/shuttleheight): ships up in the air. From the ground the ship is drawn larger about its middle
and darkens the ground beside it; from the level below only that shadow is seen; on board the ground is drawn smaller,
as far as the screen reaches. All at 0, 90 and odd angles, with the mouse on the resized things. At last the way to the
orbit and back with the scene's keys.
"""
import math, time

from PIL import Image

from shuttle_cases import dist, fly_log, rot, wait_log

NOSE, TAIL = (0xF0, 0xE0, 0x00), (0xE0, 0x00, 0xE0)
MARK = (0x00, 0xA0, 0xE0)
NOSE_AT, TAIL_AT = (30, 34), (30, 27)  # Turfs of the ship
MIDDLE = (30, 30.5)
SEAT = (30, 32)
HALF = (3.5, 4)  # Of the ship's 7 by 8 tiles
VIEW = 15
DARK = 0.45
TOL = 0.08  # Tiles


class Pic:
    def __init__(self, path):
        im = Image.open(path).convert("RGB")
        self.size, self.px = im.size, im.load()
        self.tile = im.size[0] / VIEW

    def at(self, eye, point):
        return (self.size[0] / 2 + (point[0] - eye[0]) * self.tile, self.size[1] / 2 - (point[1] - eye[1]) * self.tile)

    def colour(self, eye, point):
        x, y = self.at(eye, point)
        return self.px[round(x), round(y)] if 0 <= x < self.size[0] and 0 <= y < self.size[1] else None

    def find(self, colour):
        """The middle of a colour's pixels and the side of a square of that many, in pixels"""
        n = sx = sy = 0
        for y in range(self.size[1]):
            for x in range(self.size[0]):
                if self.px[x, y] == colour:
                    n, sx, sy = n + 1, sx + x + 0.5, sy + y + 0.5
        return None if n < 100 else ((sx / n, sy / n), math.sqrt(n))


def near(colour, want, tol=8):
    return colour is not None and max(abs(a - b) for a, b in zip(colour, want)) <= tol


def pic(p):
    p.framedump(2, 2)
    files = sorted((p.dir / "framedump").glob("*.png"))
    return Pic(files[-1]) if files else None


def wait_pic(p, check, timeout=5.0):
    end = time.time() + timeout
    while True:
        shot = pic(p)
        fails = check(shot) if shot else ["no frame"]
        if not fails or time.time() > end:
            return shot, fails


def expect_square(shot, colour, name, eye, point, scale):
    found = shot.find(colour)
    if found is None:
        return [f"{name} not drawn"]
    at, side = found
    want = shot.at(eye, point)
    fails = []
    if dist(at, want) > TOL * shot.tile:
        fails.append(f"{name} at {at[0]:.1f},{at[1]:.1f}, want {want[0]:.1f},{want[1]:.1f}")
    if abs(side / shot.tile - scale) > TOL:
        fails.append(f"{name} is {side / shot.tile:.2f} tiles wide, want {scale:.2f}")
    return fails


def ship_point(pose, turf, scale):
    r = rot(pose[2], (turf[0] - MIDDLE[0], turf[1] - MIDDLE[1]))
    return (pose[0] + r[0] * scale, pose[1] + r[1] * scale)


def ground_point(pose, turf, scale):
    r = rot(-pose[2], (turf[0] - pose[0], turf[1] - pose[1]))
    return (MIDDLE[0] + r[0] / scale, MIDDLE[1] + r[1] / scale)


def shadow_middle(pose, top, height):
    length = max(HALF) * (top - 1) + 1.5
    return (pose[0] + 0.4 * length * height, pose[1] - length * height)


def shaded(height):
    k = 1 - DARK * (1 - 0.25 * height)
    return tuple(c * k for c in MARK)


def pick(p, eye, point):
    s = p.screen()
    x = float(s["width"]) / 2 + (point[0] - eye[0]) * float(s["width"]) / VIEW
    y = float(s["height"]) / 2 - (point[1] - eye[1]) * float(s["height"]) / VIEW
    return round(x), round(y)


def pose_ship(p, pose, height):
    p.command(f"pose {pose[0]} {pose[1]} {pose[2]} {height}")


def ground_part(case, p):
    """Eye on the ground: the ship's size and place, its shadow, the mouse on it"""
    fails, eye = [], (31, 31)
    p.command("levels 1")
    p.command(f"watch {eye[0]} {eye[1]} 1")
    for a, h in ((0, 0), (0, 0.4), (0, 0.75), (90, 0.6), (37, 0.75), (180, 0.4)):
        pose, scale = (31, 31, a), 1 + 0.5 * h
        pose_ship(p, pose, h)

        def check(shot, scale=scale):
            return (expect_square(shot, NOSE, "nose", eye, ship_point(pose, NOSE_AT, scale), scale) +
                    expect_square(shot, TAIL, "tail", eye, ship_point(pose, TAIL_AT, scale), scale))

        shot, f = wait_pic(p, check)
        print(f"  {case}: from the ground, {a} degrees, height {h}: drawn {scale:.2f}x: {'ok' if not f else f}")
        fails += [f"{case}: from the ground at {a} degrees, height {h}: {x}" for x in f]
        if h == 0.75 and shot and not check(shot, 1):
            fails.append(f"{case}: a ship at its plain size passes the check at height {h}")
        got = p.pick(*pick(p, eye, ship_point(pose, (NOSE_AT[0], NOSE_AT[1] + 0.35), scale))).get("atom")
        if not str(got).startswith(f"turf:{NOSE_AT[0]},{NOSE_AT[1]},"):
            fails.append(f"{case}: from the ground at {a} degrees, height {h}: pick near the far end of the nose gives {got}")

    # The shadow beside the ship
    pose = (31, 31, 0)
    pose_ship(p, pose, 0.75)
    p.command("mark 32 25")
    eye = (36, 31)
    p.command(f"watch {eye[0]} {eye[1]} 1")
    _, f = wait_pic(p, lambda s: [] if near(s.colour(eye, (32, 25)), shaded(0.75)) else
                    [f"the mark in the shadow is {s.colour(eye, (32, 25))}, want {shaded(0.75)}"])
    fails += [f"{case}: shadow: {x}" for x in f]
    pose_ship(p, pose, 0)
    _, f = wait_pic(p, lambda s: [] if near(s.colour(eye, (32, 25)), MARK) else ["the mark is dark with the ship on the ground"])
    fails += [f"{case}: shadow: {x}" for x in f]
    return fails


def below_part(case, p):
    """The ship one level up: only its shadow"""
    fails, eye, pose = [], (36, 31), (31, 31, 0)
    p.command("levels 2")
    p.command("mark 32 28")
    p.command("mark 37 34")
    p.command("upper 1")
    for h in (0, 0.5):
        pose_ship(p, pose, h)
        mid = shadow_middle(pose, 1.25, 1 + h)
        inside = (round(mid[0]), round(mid[1]))
        p.command(f"mark {inside[0]} {inside[1]}")

        def check(shot):
            f = [f"{n} of the ship drawn" for n, c in (("nose", NOSE), ("tail", TAIL)) if shot.find(c)]
            if not near(shot.colour(eye, inside), shaded(1 + h)):
                f.append(f"no shadow at {inside}: {shot.colour(eye, inside)}, want {shaded(1 + h)}")
            if not near(shot.colour(eye, (37, 34)), MARK):
                f.append("the mark off the shadow is dark")
            return f

        _, f = wait_pic(p, check)
        print(f"  {case}: ship one level up, height {h}: shadow only: {'ok' if not f else f}")
        fails += [f"{case}: ship one level up, height {h}: {x}" for x in f]
    p.command("upper 0")
    return fails


def board_part(case, p):
    """On board: the ground's size and place, a thing past the plain view, the mouse on both"""
    fails = []
    p.command("levels 1")
    p.command("board")
    for upper, a, h in ((0, 0, 0.75), (0, 90, 0.4), (0, 37, 0.75), (1, 20, 0.6)):
        pose = (38, 45, a)
        if upper:
            p.command("levels 2")
            p.command("upper 1")
        pose_ship(p, pose, h)
        scale = (1 + 0.25 * h) * 1.25 if upper else 1 + 0.5 * h
        # A mark west of the ship on the screen, near its edge
        out = rot(a, (-6.2 * scale, 0))
        mark = (round(pose[0] + out[0]), round(pose[1] + out[1]))
        p.command(f"markonly {mark[0]} {mark[1]}")
        where = ground_point(pose, mark, scale)

        def check(shot, scale=scale):
            return (expect_square(shot, NOSE, "nose", SEAT, NOSE_AT, 1) +
                    expect_square(shot, MARK, "mark", SEAT, ground_point(pose, mark, scale), 1 / scale))

        shot, f = wait_pic(p, check)
        label = f"on board, level {upper + 1}, {a} degrees, height {h}"
        print(f"  {case}: {label}: ground 1/{scale:.2f}: {'ok' if not f else f}")
        fails += [f"{case}: {label}: {x}" for x in f]
        if h == 0.75 and shot and not check(shot, 1):
            fails.append(f"{case}: a ground at its plain size passes the check at height {h}")
        got = p.pick(*pick(p, SEAT, where)).get("atom")
        # Through an open turf the mouse finds that turf, the one over the mark
        if got != f"turf:{mark[0]},{mark[1]},{upper + 1}":
            fails.append(f"{case}: {label}: pick on the mark at {mark} gives {got}")
        # A crate there: it has to be sent, and found
        p.command(f"crate {mark[0]} {mark[1]}")
        end = time.time() + 3
        name = None
        while name != "crate" and time.time() < end:
            name = p.pick(*pick(p, SEAT, where)).get("name")
        if name != "crate":
            fails.append(f"{case}: {label}: pick on the crate at {mark} gives {name}")
        mark_log = len(fly_log(0))
        x, y = pick(p, SEAT, where)
        time.sleep(0.3)  # Past the double click time
        p.press(x, y)
        p.release(x, y)
        click = wait_log("click crate", mark_log, 3)
        if not click or click[0] != f"{mark[0]},{mark[1]},1":
            fails.append(f"{case}: {label}: click on the crate at {mark}: {click}")
        got = p.pick(*pick(p, SEAT, (30, 33))).get("name")
        if got != "console":
            fails.append(f"{case}: {label}: pick on the ship's console gives {got}")
    p.command("upper 0")
    return fails


def orbit_part(case, p):
    """With the keys: up through both levels until it is gone, and back to a hover"""
    fails, eye = [], (36, 31)
    p.command(f"watch {eye[0]} {eye[1]} 1")
    pose_ship(p, (30, 30.5, 0), 0.8)
    p.command("mark 31 29")

    def state(want, timeout):
        end = time.time() + timeout
        while time.time() < end:
            mark = len(fly_log(0))
            p.command("report")
            got = wait_log("report", mark, 3)
            if got and want(got):
                return got
            time.sleep(0.2)
        return None

    p.command("key o 1")
    p.command("key o 0")
    if not state(lambda g: g[4] == "3", 15):
        return [f"{case}: the ship did not get to the orbit"]
    _, f = wait_pic(p, lambda s: [n for n, c in (("nose", NOSE), ("tail", TAIL)) if s.find(c)] +
                    ([] if near(s.colour(eye, (31, 29)), MARK) else ["shadow"]))
    fails += [f"{case}: in orbit: {x} still drawn" for x in f]
    p.command("key o 1")
    p.command("key o 0")
    got = state(lambda g: g[4] == "1" and abs(float(g[3]) - 0.25) < 0.01, 20)
    print(f"  {case}: back from the orbit: {got}")
    if not got:
        return fails + [f"{case}: the ship did not come back to a hover"]
    pose = (float(got[0]), float(got[1]), float(got[2]))
    _, f = wait_pic(p, lambda s: expect_square(s, TAIL, "tail", eye, ship_point(pose, TAIL_AT, 1.0625), 1.0625))
    return fails + [f"{case}: back from the orbit: {x}" for x in f]


def run_shuttleheight(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttleheight", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.command("hud 0")
        p.command("testlook")
        for part in (ground_part, below_part, board_part, orbit_part):
            fails += part(case, p)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
