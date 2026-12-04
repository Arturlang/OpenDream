"""Client cases of the shuttle grid work (scenes/shuttle): a second level's grid on level 1's map, at a place and
angle set from DM. Checked from frame dumps (the window's pixels) and probe picks, no real input.

shuttleout: eye on level 1. The ship's marks are where its transform puts them at 0, 90 and 30 degrees, the crate
    keeps its tile, picks find the crate and a ship turf, and in flight the ship moves between server ticks.
shuttleboard: eye on the ship. The ship stays upright and still on screen while level 1's marks move and turn; the
    wall hides the tile behind it; picks find a ship turf and a level 1 turf.
"""
import math, time
from pathlib import Path

from PIL import Image

COLOURS = {"mob": (255, 255, 255), "marka": (0xF0, 0xE0, 0x00), "markb": (0xE0, 0x00, 0xE0),
           "markc": (0x00, 0xE0, 0xE0), "crate": (0xFF, 0x80, 0x00), "hostmark": (0xC0, 0x00, 0x00),
           "hostmark2": (0x00, 0xA0, 0x00), "shipfloor": (0x30, 0x50, 0xC0)}
SHIP = {"marka": (2, 2), "markb": (6, 2), "markc": (2, 5), "crate": (4, 3)}
HOST = {"hostmark": (10, 12), "hostmark2": (15, 13)}
SHIP_CENTRE = (4, 3.5)
MOB_HOST = (12, 3)
MOB_SHIP = (3, 4)
TOL_PX = 3.0
TOL_DEG = 2.0


def rot(a, v):
    c, s = math.cos(math.radians(a)), math.sin(math.radians(a))
    return (v[0] * c - v[1] * s, v[0] * s + v[1] * c)


def origin(cx, cy, a):
    """Where ship point (0, 0) is on level 1 for a ship centre (cx, cy) and angle a (scene.dm ship_place)"""
    r = rot(a, SHIP_CENTRE)
    return (cx - r[0], cy - r[1])


def ship_to_host(pose, v):
    p, r = origin(*pose), rot(pose[2], v)
    return (p[0] + r[0], p[1] + r[1])


def host_to_ship(pose, h):
    p = origin(*pose)
    return rot(-pose[2], (h[0] - p[0], h[1] - p[1]))


class Shot:
    """Centroid and box of each colour in a frame dump"""
    def __init__(self, path):
        im = Image.open(path).convert("RGB")
        self.size = im.size
        self.px = im.load()
        want = {c: n for n, c in COLOURS.items()}
        acc = {}
        w, h = im.size
        for y in range(h):
            for x in range(w):
                n = want.get(self.px[x, y])
                if n is None:
                    continue
                a = acc.setdefault(n, [0, 0, 0, x, y, x, y])
                a[0] += 1; a[1] += x; a[2] += y
                a[3] = min(a[3], x); a[4] = min(a[4], y); a[5] = max(a[5], x); a[6] = max(a[6], y)
        self.found = {n: (a[1] / a[0], a[2] / a[0], a[0]) for n, a in acc.items() if a[0] >= 20}
        self.box = {n: (a[3], a[4], a[5], a[6]) for n, a in acc.items()}

    def at(self, name):
        f = self.found.get(name)
        return None if f is None else (f[0], f[1])

    def scale(self):
        """Window pixels per tile, from the player's 32 px box"""
        b = self.box["mob"]
        return b[2] - b[0] + 1

    def expect(self, eye, point):
        """Window pixel of a map point (in the eye's frame), from the player's place on screen"""
        m, t = self.at("mob"), self.scale()
        return (m[0] + (point[0] - eye[0]) * t, m[1] - (point[1] - eye[1]) * t)


def dist(a, b):
    return math.hypot(a[0] - b[0], a[1] - b[1])


def screen_angle(a, b):
    """Angle in degrees of the line a -> b on screen, counterclockwise, y up"""
    return math.degrees(math.atan2(-(b[1] - a[1]), b[0] - a[0]))


def angle_diff(a, b):
    return abs((a - b + 180) % 360 - 180)


def last_dump(p, frames=3):
    p.framedump(frames, frames)
    files = sorted((p.dir / "framedump").glob("*.png"))
    return Shot(files[-1]) if files else None


def wait_shot(p, check, timeout=4.0):
    """Frame dumps until check(shot) gives no fails (the pose has come and the lerp ended), or the timeout: then
    the fails of the last one"""
    end = time.time() + timeout
    fails = ["no frame"]
    while time.time() < end:
        shot = last_dump(p)
        if shot is not None and "mob" in shot.found:
            fails = check(shot)
            if not fails:
                return shot, []
        time.sleep(0.1)
    return None, fails


def check_outside(pose):
    def check(shot):
        fails = []
        for name, v in SHIP.items():
            got, want = shot.at(name), shot.expect(MOB_HOST, ship_to_host(pose, v))
            if got is None:
                fails.append(f"{name} not drawn")
            elif dist(got, want) > TOL_PX:
                fails.append(f"{name} at {got[0]:.1f},{got[1]:.1f}, want {want[0]:.1f},{want[1]:.1f}")
        a, b = shot.at("marka"), shot.at("markb")
        if a and b and angle_diff(screen_angle(a, b), pose[2]) > TOL_DEG:
            fails.append(f"ship drawn at {screen_angle(a, b):.1f} degrees, want {pose[2]}")
        return fails
    return check


def check_board(pose):
    def check(shot):
        fails = []
        for name, v in SHIP.items():
            got, want = shot.at(name), shot.expect(MOB_SHIP, v)
            if got is None:
                fails.append(f"{name} not drawn")
            elif dist(got, want) > TOL_PX:
                fails.append(f"{name} at {got[0]:.1f},{got[1]:.1f}, want {want[0]:.1f},{want[1]:.1f} (ship upright)")
        got, want = shot.at("hostmark"), shot.expect(MOB_SHIP, host_to_ship(pose, HOST["hostmark"]))
        if got is None:
            fails.append("hostmark not drawn")
        elif dist(got, want) > TOL_PX:
            fails.append(f"hostmark at {got[0]:.1f},{got[1]:.1f}, want {want[0]:.1f},{want[1]:.1f}")
        # The wall at (5,4) hides (6,4) from the player at (3,4): no floor there
        x, y = shot.expect(MOB_SHIP, (6, 4))
        if shot.px[int(x), int(y)] == COLOURS["shipfloor"]:
            fails.append("tile 6,4 behind the wall is drawn")
        return fails
    return check


def rt_point(p, shot, wx, wy):
    """Window pixel -> render target pixel (the probe's pick), from the player's sprite in both"""
    s = p.screen()
    mob = next(x for x in s["sprites"] if x.get("icon_state") == "mob" and not x.get("screen"))
    b = shot.box["mob"]
    k = (b[2] - b[0] + 1) / float(mob["w"])
    return float(mob["x"]) + (wx - b[0]) / k, float(mob["y"]) + (wy - b[1]) / k  # the probe's y is from the top


def pick_at(p, shot, point):
    x, y = rt_point(p, shot, *point)
    return p.pick(round(x), round(y))


def flight_frames(p, name, frames=120):
    """Positions of a colour in each kept frame of a dump, and the dump's length in ms"""
    res = p.framedump(frames, frames)
    out = []
    for f in sorted((p.dir / "framedump").glob("*.png")):
        at = Shot(f).at(name)
        if at:
            out.append(at)
    return out, float(res.get("ms", 0))


def pose(p, pose_):
    p.command(f"pose {pose_[0]} {pose_[1]} {pose_[2]}")


def run_shuttleout(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttle", 600, 600, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        shot30 = None
        for a in (0, 90, 30):
            pose_ = (12, 7.5, a)
            pose(p, pose_)
            shot, f = wait_shot(p, check_outside(pose_))
            fails += [f"{case}: eye on level 1, {a} degrees: {x}" for x in f]
            if a == 30:
                shot30 = shot
        if shot30 is not None:
            Path(p.dir / "shuttleout_30.png").write_bytes(sorted((p.dir / "framedump").glob("*.png"))[-1].read_bytes())
            got = pick_at(p, shot30, shot30.at("crate"))
            if got.get("name") != "crate":
                fails.append(f"{case}: pick on the crate at 30 degrees gives {got}")
            got = pick_at(p, shot30, shot30.at("markb"))
            if got.get("atom") != "turf:6,2,2":
                fails.append(f"{case}: pick on markb at 30 degrees gives {got}, want turf:6,2,2")
        # In flight: the ship moves between server ticks (10 a second), not only at each
        p.command("fly")
        time.sleep(0.5)
        at, ms = flight_frames(p, "marka")
        distinct = len({(round(x, 1), round(y, 1)) for x, y in at})
        ticks = ms / 100
        print(f"  {case}: in flight marka had {distinct} places in {len(at)} kept frames, {ticks:.1f} ticks")
        if len(at) < 2 or dist(at[0], at[-1]) < 3:
            fails.append(f"{case}: in flight marka did not move ({len(at)} frames)")
        elif distinct < ticks * 2:
            fails.append(f"{case}: in flight marka had {distinct} places in {ticks:.0f} ticks: no lerp between ticks")
        # Far away (out of PVS range, off level 1) and back: gone, then drawn at its place again
        pose(p, (400, 400, 45))
        shot, f = wait_shot(p, lambda s: [f"{n} still drawn" for n in SHIP if s.at(n)])
        fails += [f"{case}: ship far away: {x}" for x in f]
        back = (12, 7.5, 60)
        pose(p, back)
        shot, f = wait_shot(p, check_outside(back), timeout=6)
        fails += [f"{case}: ship back from far away: {x}" for x in f]
        pose(p, (12, 7.5, 0))
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_shuttleboard(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttle", 600, 600, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.command("board")
        for a in (0, 30, 90):
            pose_ = (12, 7.5, a)
            pose(p, pose_)
            shot, f = wait_shot(p, check_board(pose_))
            fails += [f"{case}: eye on the ship, {a} degrees: {x}" for x in f]
            if a == 30 and shot is not None:
                Path(p.dir / "shuttleboard_30.png").write_bytes(sorted((p.dir / "framedump").glob("*.png"))[-1].read_bytes())
                got = pick_at(p, shot, shot.at("markb"))
                if got.get("atom") != "turf:6,2,2":
                    fails.append(f"{case}: pick on markb gives {got}, want turf:6,2,2")
                got = pick_at(p, shot, shot.at("hostmark"))
                if got.get("atom") != "turf:10,12,1":
                    fails.append(f"{case}: pick on hostmark gives {got}, want turf:10,12,1")
        # In flight: the ship stays still on screen, level 1 moves
        p.command("fly")
        time.sleep(0.5)
        ship, _ = flight_frames(p, "marka", 60)
        host, _ = flight_frames(p, "hostmark", 60)
        if len(ship) < 2 or max(dist(ship[0], x) for x in ship) > 1.5:
            fails.append(f"{case}: in flight the ship moved on screen: {ship[:3]}...")
        if len(host) < 2 or dist(host[0], host[-1]) < 2:
            fails.append(f"{case}: in flight level 1 did not move on screen ({len(host)} frames)")
        pose(p, (12, 7.5, 0))
        p.command("leave")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
