"""shuttleheight (scenes/shuttleheight): ships up in the air. From the ground the ship is drawn larger about its middle;
from the level below only its shadow is seen, straight under it and not under a roof; on board the ground is drawn
smaller, as far as the screen reaches, and roofs hide the rooms under them. All at 0, 90 and odd angles, with the mouse on
the resized things. At last the way to the orbit and back with the scene's keys.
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
    return fails


def below_part(case, p):
    """The ship one level up: only its shadow, straight under it, larger the higher it is; none under a roof"""
    fails, eye, pose = [], (31, 31), (31, 31, 0)
    p.command("levels 2")
    p.command("upper 1")
    p.command(f"watch {eye[0]} {eye[1]} 1")
    for h in (0, 0.5):
        size = 1.25 * (1 + 0.25 * h)
        reach = HALF[1] * size
        # North and south of the middle alike: just inside the edge as dark, just outside not dark
        soft = 0.1 + 0.3 * (1 + h)  # Tiles
        inside, outside = math.floor(reach - soft * 2), math.ceil(reach + soft * 3)
        p.command("markonly 31 31")
        for d in (inside, -inside, outside, -outside):
            p.command(f"mark 31 {31 + d}")
        pose_ship(p, pose, h)

        def check(shot):
            f = [f"{n} of the ship drawn" for n, c in (("nose", NOSE), ("tail", TAIL)) if shot.find(c)]
            for d, want, what in ((inside, shaded(1 + h), "in"), (-inside, shaded(1 + h), "in"),
                                  (outside, MARK, "off"), (-outside, MARK, "off")):
                got = shot.colour(eye, (31, 31 + d))
                if got is not None and not near(got, want, 12):
                    f.append(f"{what} the shadow, {d} from the middle: {got}, want {tuple(round(c) for c in want)}")
            return f

        _, f = wait_pic(p, check)
        print(f"  {case}: ship one level up, height {h}: shadow only, straight under it: {'ok' if not f else f}")
        fails += [f"{case}: ship one level up, height {h}: {x}" for x in f]

    # In the building, the ship over its roof: the west half of the shadow is on the roof, the east half on the grass
    eye, pose = (28, 41), (30, 41, 0)
    p.command(f"watch {eye[0]} {eye[1]} 1")
    p.command("markonly 28 38")
    p.command("mark 32 41")
    pose_ship(p, pose, 0)

    def check_roof(shot):
        f = [f"{n} of the ship drawn" for n, c in (("nose", NOSE), ("tail", TAIL)) if shot.find(c)]
        if not near(shot.colour(eye, (28, 38)), MARK):
            f.append(f"shadow under the roof: {shot.colour(eye, (28, 38))}")
        if not near(shot.colour(eye, (32, 41)), shaded(1), 12):
            f.append(f"no shadow beside the building: {shot.colour(eye, (32, 41))}")
        return f

    _, f = wait_pic(p, check_roof)
    print(f"  {case}: under a roof, the ship over it: {'ok' if not f else f}")
    fails += [f"{case}: under a roof, the ship over it: {x}" for x in f]
    p.command("upper 0")
    return fails


def roof_part(case, p):
    """On board: from the level above a roof hides the room under it, the open ground is seen; on the ground level the
    building's walls do. After the first take-off the place it stood at shows the ground."""
    fails, pose, room, grass = [], (28, 33, 0), (28, 40), (37, 31)
    p.command("levels 2")
    p.command("board")
    p.command(f"markonly {room[0]} {room[1]}")
    p.command("upper 1")
    pose_ship(p, pose, 0.6)
    scale = 1.25 * (1 + 0.25 * 0.6)

    def check(shot):
        f = ["the room under the roof is seen"] if shot.find(MARK) else []
        got = shot.colour(SEAT, ground_point(pose, (28, 42), scale))
        if got is None or got[0] < got[1] + 20:
            f.append(f"no roof over the building: {got}")
        return f

    _, f = wait_pic(p, check)
    got = p.pick(*pick(p, SEAT, ground_point(pose, room, scale))).get("atom")
    if got != f"turf:{room[0]},{room[1]},2":
        f.append(f"pick on the roof gives {got}")
    p.command(f"mark {grass[0]} {grass[1]}")
    _, g = wait_pic(p, lambda s: expect_square(s, MARK, "mark on the open ground", SEAT, ground_point(pose, grass, scale), 1 / scale))
    f += g
    print(f"  {case}: on board over a roof: {'ok' if not f else f}")
    fails += [f"{case}: on board over a roof: {x}" for x in f]

    # Where the ship was built: its turfs left with it. A turf of the ship there would have the nose's colour
    pose = (30, 36, 0)
    pose_ship(p, pose, 0.6)
    _, f = wait_pic(p, lambda s: expect_square(s, TAIL, "tail", SEAT, TAIL_AT, 1))
    got = p.pick(*pick(p, SEAT, ground_point(pose, (30, 29), scale))).get("atom")
    if got != "turf:30,29,2":
        f.append(f"pick where the ship stood gives {got}")
    print(f"  {case}: where the ship stood: {'ok' if not f else f}")
    fails += [f"{case}: where the ship stood: {x}" for x in f]

    # On the ground level with plain sight, hovering high beside the building: its walls hide the room
    p.command("upper 0")
    p.command("levels 1")
    p.command("seeall 0")
    p.command(f"markonly {room[0]} {room[1]}")
    pose_ship(p, (28, 33, 0), 0.75)
    time.sleep(1.5)  # A ship that just moved is seen through, as in flight
    _, f = wait_pic(p, lambda s: ["the room is seen over the walls"] if s.find(MARK) else [])
    print(f"  {case}: on board beside a building: {'ok' if not f else f}")
    fails += [f"{case}: on board beside a building: {x}" for x in f]

    # From the ground a ship that is up hides no ground with its walls: nothing black round it
    p.command("watch 34 25 1")
    pose_ship(p, (33, 30.5, 20), 0.75)
    time.sleep(1.5)

    def check_black(shot):
        n = sum(1 for y in range(0, shot.size[1], 4) for x in range(0, shot.size[0], 4) if shot.px[x, y] == (0, 0, 0))
        return [f"{n} black points round the ship"] if n > 20 else []

    for rays, sight in ((0, "plain sight"), (1, "Line of sight")):
        p.command(f"rays {rays}")
        time.sleep(0.5)
        _, f = wait_pic(p, check_black)
        print(f"  {case}: from the ground, {sight}, ship up: {'ok' if not f else f}")
        fails += [f"{case}: from the ground, {sight}, ship up: {x}" for x in f]
    p.command("rays 0")
    p.command("seeall 1")
    return fails


def board_part(case, p):
    """On board: the ground's size and place, a thing past the plain view, the mouse on both"""
    fails = []
    p.command("levels 1")
    p.command("board")
    for upper, a, h in ((0, 0, 0.75), (0, 90, 0.4), (0, 37, 0.75), (1, 20, 0.6)):
        pose = (38, 28, a)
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
    p.command("markonly 31 29")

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
        for part in (ground_part, below_part, roof_part, board_part, orbit_part):
            fails += part(case, p)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
