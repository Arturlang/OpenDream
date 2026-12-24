"""Client cases of the shuttle grid work (scenes/shuttle): a second level's grid on level 1's map, at a place and
angle set from DM. Checked from frame dumps (the window's pixels) and probe picks, no real input.

shuttleout: eye on level 1. The ship's marks are where its transform puts them at 0, 90 and 30 degrees, the crate
    keeps its tile, picks find the crate and a ship turf, and in flight the ship moves between server ticks.
shuttleboard: eye on the ship. The ship stays upright and still on screen while level 1's marks move and turn; the
    wall hides the tile behind it; picks find a ship turf and a level 1 turf; the outside of the ship has no black
    cells (the ship's own walls do not shade the host).
shuttlefly: scenes/shuttlefly, a /datum/od_grid flown by set_input. A set flight ends at the pose that this file's copy
    of the flight model (OpenDreamRuntime/Map/GridFlight.cs) gives; on board the host's beacons are where that pose
    puts them; the ship hides host atoms on a higher plane under it, on board and from outside; key to pixel of a turn.
"""
import math, sys, time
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
        # SHUTTLE-7: the ship's walls shade the outside in any pose (sight in world space); case shuttlesight
        return fails
    return check


def black_outside(shot, eye, ship_box, radius):
    """Black pixels within radius tiles of the eye that are off the ship's tiles (ship_box in the eye's frame)"""
    m, t = shot.at("mob"), shot.scale()
    count = 0
    for py in range(int(m[1] - radius * t), int(m[1] + radius * t), 3):
        for px in range(int(m[0] - radius * t), int(m[0] + radius * t), 3):
            vx, vy = eye[0] + (px - m[0]) / t, eye[1] - (py - m[1]) / t
            if math.hypot(vx - eye[0], vy - eye[1]) > radius:
                continue
            if ship_box[0] - 0.1 <= vx <= ship_box[2] + 0.1 and ship_box[1] - 0.1 <= vy <= ship_box[3] + 0.1:
                continue
            if 0 <= px < shot.size[0] and 0 <= py < shot.size[1] and shot.px[px, py] == (0, 0, 0):
                count += 1
    return count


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


# SHUTTLE-6: the host obj of scenes/shuttle, and its mouse log lines ("mouse <what> ...")
HOST_BOX = (8, 9)
DIRS = {1: "N", 2: "S", 4: "E", 8: "W", 5: "NE", 6: "SE", 9: "NW", 10: "SW", 0: "-"}


def world_tile(v):
    return (math.floor(v[0] + 0.5 + 1e-4), math.floor(v[1] + 0.5 + 1e-4))


def mouse_log(what, mark, timeout=3.0):
    """Tokens of the first "mouse <what>" line of world.log after the mark, or None"""
    return wait_log(f"mouse {what}", mark, timeout)


def params(tokens):
    return dict(kv.split("=", 1) for kv in tokens[-1].split(";") if "=" in kv) if tokens else {}


def hull_ring(case, p, shot, eye, to_eye, hidden=None):
    """Just outside the hull all round the host is found; just inside, the ship. A host tile partly outside the
    turned hull whose centre is under it was left out of the mouse map whole: the mouse found nothing there.
    to_eye: a ship point in the eye's frame. hidden: a ship tile the eye does not see (the host is drawn there)."""
    # A few points of each side (a probe pick takes about 0.4 s); main 1295fb86 had nothing at the first four
    out = [(1.5, 5.62), (3.5, 5.62), (4.5, 1.38), (6.5, 1.38), (1.38, 3), (6.62, 4)]
    inside = [(2.5, 1.62), (4.5, 5.38), (1.62, 3.5), (6.38, 2.5)]
    if hidden:
        inside = [v for v in inside if max(abs(v[0] - hidden[0]), abs(v[1] - hidden[1])) > 0.5]
        # The host just past the hidden tile is behind the same wall (BYOND hides it, a line hides it): a point of
        # that side lower down instead
        near = [v for v in out if max(abs(v[0] - hidden[0]), abs(v[1] - hidden[1])) < 0.7]
        out = [v for v in out if v not in near] + [(v[0], v[1] - 1.6) for v in near]
    bad = []
    for want, points in ((",1", out), (",2", inside)):
        for v in points:
            pt = rt_point(p, shot, *shot.expect(eye, to_eye(v)))
            got = p.pick(round(pt[0]), round(pt[1])).get("atom") or "nothing"
            if got == "nothing" or (got.startswith("turf:") and not got.endswith(want)):
                bad.append(f"{v}: {got}")
    n = len(out) + len(inside)
    print(f"  {case}: round the hull: {n - len(bad)} of {n} points find the host outside and the ship inside")
    return [f"round the hull {len(bad)} of {n} points wrong: {bad[:4]}"] if bad else []


def mouse_across(case, p, shot, pose_):
    """On board, the mouse on the host obj next to the hull: hover (MouseEntered, icon-x/y under the turn), leave
    (MouseExited), click, right-click menu, drag onto the ship's crate. Each reaches DM with the host obj."""
    fails = []
    # 8 px right and 8 px up of the box's centre in its own (host) frame: icon-x 25, icon-y 24 or 25
    at = rt_point(p, shot, *shot.expect(MOB_SHIP, host_to_ship(pose_, (HOST_BOX[0] + 0.25, HOST_BOX[1] + 0.25))))
    at = (round(at[0]), round(at[1]))
    crate = rt_point(p, shot, *shot.at("crate"))
    crate = (round(crate[0]), round(crate[1]))
    hostmark = rt_point(p, shot, *shot.at("hostmark"))
    hostmark = (round(hostmark[0]), round(hostmark[1]))
    mark = len(fly_log(0))
    got = p.hover(*at)
    if got.get("name") != "hostbox":
        fails.append(f"hover on the host obj: client finds {got}")
    enter = mouse_log("enter hostbox", mark)
    prm = params(enter)
    print(f"  {case}: hover on the host obj at 30 degrees: {enter}")
    if not enter or enter[0] != f"{HOST_BOX[0]},{HOST_BOX[1]},1":
        fails.append(f"MouseEntered of the host obj: {enter}")
    elif abs(int(prm.get("icon-x", 0)) - 25) > 1 or abs(int(prm.get("icon-y", 0)) - 24.5) > 1:
        fails.append(f"MouseEntered icon-x/y {prm.get('icon-x')},{prm.get('icon-y')}, want 25,24 (+-1)")
    p.hover(*hostmark)
    if not mouse_log("exit hostbox", mark):
        fails.append("no MouseExited of the host obj")
    mark = len(fly_log(0))
    p.press(*at)
    p.release(*at)
    click = mouse_log("click hostbox", mark)
    print(f"  {case}: click on the host obj: {click}")
    if not click or click[0] != f"{HOST_BOX[0]},{HOST_BOX[1]},1":
        fails.append(f"Click of the host obj: {click}")
    items = p.context(*at).get("items") or []
    p.context_close()
    if "hostbox" not in items:
        fails.append(f"right-click menu on the host obj: {items}")
    fails += hull_ring(case, p, shot, MOB_SHIP, lambda v: v, hidden=(6, 4))  # Behind the wall at 5,4
    time.sleep(0.3)  # Past the double click time of the click above
    mark = len(fly_log(0))
    p.press(*at)
    p.hover(*crate)
    p.release(*crate)
    drop = mouse_log("drop hostbox", mark)
    if not drop or "crate" not in drop[:4]:  # "onto the crate"
        fails.append(f"drag of the host obj onto the ship's crate: {drop}")
    return [f"{case}: mouse across the hull: {x}" for x in fails]


def reach_across(case, p):
    """A player on the ship's west hull tile and the host obj diagonal to it: get_dist() 1 and get_dir() in host
    tiles, both ways (the click's log line)"""
    reach = (11, 7.5, 0)  # Ship tile 2,4 over host 9,8; the box at 8,9 is north-west of it
    p.command("edge")
    pose(p, reach)
    edge = (2, 4)

    def placed(shot):
        got = shot.at("hostmark")
        want = shot.expect(edge, host_to_ship(reach, HOST["hostmark"]))
        return [] if got and dist(got, want) <= TOL_PX else [f"hostmark at {got}, want {want}"]

    shot, f = wait_shot(p, placed)
    if f:
        return [f"{case}: reach: {x}" for x in f]
    at = rt_point(p, shot, *shot.expect(edge, host_to_ship(reach, HOST_BOX)))
    mark = len(fly_log(0))
    p.press(round(at[0]), round(at[1]))
    p.release(round(at[0]), round(at[1]))
    click = mouse_log("click hostbox", mark)
    print(f"  {case}: click on the host obj from the hull edge: {click}")
    # Tokens: x,y,z dist D dir R back D2 R2 params
    if not click or len(click) < 8:
        return [f"{case}: from the hull edge, click on the host obj next to it: {click}"]
    if [click[2], click[4], click[6], click[7]] != ["1", "9", "1", "6"]:
        return [f"{case}: from the hull edge to the host obj next to it: dist {click[2]} {DIRS.get(int(click[4]))}, "
                f"back {click[6]} {DIRS.get(int(click[7]))}; want 1 NW, back 1 SE"]
    return []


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
            # The right-click menu lists the crate (from the mouse map boxes, which carry the grid's turn)
            x, y = rt_point(p, shot30, *shot30.at("crate"))
            items = p.context(round(x), round(y)).get("items") or []
            p.context_close()
            print(f"  {case}: right-click menu on the crate at 30 degrees: {items}")
            if not items or items[0] != "crate":
                fails.append(f"{case}: right-click menu on the crate at 30 degrees: {items}")
            fails += [f"{case}: 30 degrees: {x}" for x in hull_ring(case, p, shot30, MOB_HOST, lambda v: ship_to_host((12, 7.5, 30), v))]
            # SHUTTLE-6: the click reaches DM with the ship's crate; get_dist() from the host player in host tiles
            time.sleep(0.3)  # Past the double click time
            mark = len(fly_log(0))
            p.press(round(x), round(y))
            p.release(round(x), round(y))
            click = mouse_log("click crate", mark)
            c = world_tile(ship_to_host((12, 7.5, 30), SHIP["crate"]))
            want = str(max(abs(c[0] - MOB_HOST[0]), abs(c[1] - MOB_HOST[1])))
            print(f"  {case}: click on the crate at 30 degrees: {click} (host tile {c}, dist {want})")
            if not click or click[0] != "4,3,2" or click[2] != want:
                fails.append(f"{case}: click on the crate at 30 degrees: {click}, want 4,3,2 dist {want}")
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


def run_shuttlehole(case, golden, odh, Probe, ProbeError):
    """A ship floor over hostmark: hostmark is hidden. The floor made world.turf (a hole): hostmark shows through it.
    Built again: hidden again. The same with a turf of od_ship_block 0 (a game's space type). At 0, 90, 180, 33 deg."""
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttle", 600, 600, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    tile, mark = (3, 3), (12, 6)  # A second hostmark in the player's view
    try:
        p.wait_ready()
        p.command(f"hostmark {mark[0]} {mark[1]}")
        for a in (0, 90, 180, 33):
            # The ship centre that puts ship tile (3, 3) on the mark
            r = rot(a, (tile[0] - SHIP_CENTRE[0], tile[1] - SHIP_CENTRE[1]))
            pose(p, (mark[0] - r[0], mark[1] - r[1], a))
            for verb, want in (("fill", False), ("hole", True), ("fill", False), ("breach", True), ("fill", False)):
                p.command(f"{verb} {tile[0]} {tile[1]}")
                shot, f = wait_shot(p, lambda s: [] if ("hostmark" in s.found) == want else ["hostmark seen" if not want else "hostmark hidden"])
                print(f"  {case}: {a} degrees, {verb}: hostmark {'seen' if want != bool(f) else 'hidden'}")
                fails += [f"{case}: {a} degrees, after {verb}: {x}" for x in f]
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
                for name in ("crate", "hostmark"):
                    x, y = rt_point(p, shot, *shot.at(name))
                    items = p.context(round(x), round(y)).get("items") or []
                    p.context_close()
                    print(f"  {case}: right-click menu on {name} at 30 degrees: {items}")
                fails += mouse_across(case, p, shot, pose_)
        fails += reach_across(case, p)
        p.command("board")
        wait_shot(p, check_board((11, 7.5, 0)))  # The player's step back has ended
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


# scenes/shuttlefly
FLY_COLOURS = {"mob": (255, 255, 255), "nose": (0xF0, 0xE0, 0x00), "seat": (0xA0, 0x60, 0x20),
               "crate": (0xFF, 0x80, 0x00), "beacon": (0x00, 0xA0, 0x00), "hostobj": (0xE0, 0x00, 0xE0),
               "hostmob": (0x00, 0xE0, 0xE0)}
FLY_PIVOT = (23, 22)  # Centre of the ship's turfs 20,20 to 26,24: the datum's pivot
FLY_SEAT = (23, 22)  # The player's ship turf
FLY_LEAVE = (23, 15)  # The player's host turf after "leave"
FLY_BEACONS = [(x, y) for x in range(4, 45, 8) for y in range(4, 45, 8)]
FLY_TUNING = dict(thrust=3.0, turn_thrust=90.0, max_speed=8.0, max_turn=60.0, damping=0.05, brake=1.5)
FLY_SCRIPT = [(20, 1, 0, 0, 0), (10, 0, 0, 1, 0), (10, 1, 0, 0, 0), (10, 0, 1, 0, 0), (30, 0, 0, 0, 1)]  # scene.dm


class FlyShot(Shot):
    def __init__(self, path):
        global COLOURS
        old, COLOURS = COLOURS, FLY_COLOURS
        try:
            super().__init__(path)
        finally:
            COLOURS = old
        self.path = path

    def count(self, name):
        want = FLY_COLOURS[name]
        w, h = self.size
        return sum(1 for y in range(0, h, 2) for x in range(0, w, 2) if self.px[x, y] == want)

    def blobs(self, name):
        """Centres of the connected areas of a colour (20 pixels or more)"""
        want = FLY_COLOURS[name]
        w, h = self.size
        seen, out = set(), []
        for y in range(h):
            for x in range(w):
                if (x, y) in seen or self.px[x, y] != want:
                    continue
                stack, pts = [(x, y)], []
                seen.add((x, y))
                while stack:
                    a, b = stack.pop()
                    pts.append((a, b))
                    for c, d in ((a + 1, b), (a - 1, b), (a, b + 1), (a, b - 1)):
                        if 0 <= c < w and 0 <= d < h and (c, d) not in seen and self.px[c, d] == want:
                            seen.add((c, d))
                            stack.append((c, d))
                if len(pts) >= 20:
                    out.append((sum(p[0] for p in pts) / len(pts), sum(p[1] for p in pts) / len(pts)))
        return out


def fly_step(s, inp, dt):
    """One tick of GridFlight.Step (OpenDreamRuntime/Map/GridFlight.cs). s: [x, y, angle, vx, vy, w]."""
    x, y, a, vx, vy, w = s
    forward, strafe, turn, brake = inp
    t = FLY_TUNING
    sin, cos = math.sin(math.radians(a)), math.cos(math.radians(a))
    to_ship = lambda v: (v[0] * cos + v[1] * sin, -v[0] * sin + v[1] * cos)
    to_host = lambda v: (v[0] * cos - v[1] * sin, v[0] * sin + v[1] * cos)
    sign = lambda v: (v > 0) - (v < 0)
    if brake > 0:
        b = min(brake, 1) * t["brake"]
        if (vx, vy) != (0, 0):
            lx, ly = to_ship((vx, vy))
            cx, cy = to_host((-sign(lx) * t["thrust"] * b, -sign(ly) * t["thrust"] * b))
            cx, cy = cx * dt, cy * dt
            if math.hypot(cx, cy) >= math.hypot(vx, vy):
                vx = vy = 0.0
            else:
                vx, vy = vx + cx, vy + cy
        if w != 0:
            c = t["turn_thrust"] * b * dt
            w = 0.0 if abs(w) <= c else w - sign(w) * c
    wx, wy = strafe, forward
    if (wx, wy) != (0, 0):
        n = math.hypot(wx, wy)
        k = t["thrust"] * n / max(abs(wx), abs(wy))
        fx, fy = wx * k, wy * k
        lv = to_ship((vx, vy))
        fn = math.hypot(fx, fy)
        mwx, mwy = fx / fn * t["max_speed"], fy / fn * t["max_speed"]
        px_, py_ = (mwx - lv[0]) / dt, (mwy - lv[1]) / dt
        pn = math.hypot(px_, py_)
        final = (0.0, 0.0)
        if pn > 0:
            dx, dy = px_ / pn, py_ / pn
            d = fx * dx + fy * dy
            final = (d * dx, d * dy)
            if math.hypot(*lv) >= t["max_speed"] and fx * lv[0] + fy * lv[1] > 0:
                final = (0.0, 0.0)
            if math.hypot(*final) > pn:
                final = (px_, py_)
        hx, hy = to_host(final)
        vx, vy = vx + hx * dt, vy + hy * dt
    if turn != 0:
        acc = max((-t["max_turn"] - w) / dt, min((t["max_turn"] - w) / dt, t["turn_thrust"] * turn))
        w += acc * dt
    keep = max(0.0, min(1.0, 1 - dt * t["damping"]))
    vx, vy, w = vx * keep, vy * keep, w * keep
    return [x + vx * dt, y + vy * dt, (a + w * dt) % 360, vx, vy, w]


def fly_expected(start, dt):
    s = [start[0], start[1], start[2], 0.0, 0.0, 0.0]
    for ticks, forward, strafe, turn, brake in FLY_SCRIPT:
        for _ in range(ticks):
            s = fly_step(s, (forward, strafe, turn, brake), dt)
    return s


def fly_log(after):
    """Lines of world.log in the scene's server log after a marker line count"""
    # The scene server has two logs (odh.py scene-prestart): client.py knows the running one
    main = sys.modules.get("__main__")
    path = main.server_log() if hasattr(main, "server_log") else \
        Path(__file__).resolve().parent.parent / "out" / "scene_od_server.log"
    lines = path.read_text("utf-8", "replace").splitlines() if path.exists() else []
    return lines[after:]


def wait_log(prefix, after, timeout):
    end = time.time() + timeout
    while time.time() < end:
        for ln in fly_log(after):
            if f"world.log: {prefix}" in ln:
                return ln.split(f"world.log: {prefix}", 1)[1].split()
        time.sleep(0.1)
    return None


def fly_host_to_ship(pose, h):
    """A host point in the ship's frame (pivot FLY_PIVOT at pose (x, y, angle))"""
    v = rot(-pose[2], (h[0] - pose[0], h[1] - pose[1]))
    return (FLY_PIVOT[0] + v[0], FLY_PIVOT[1] + v[1])


def fly_ship_to_host(pose, v):
    r = rot(pose[2], (v[0] - FLY_PIVOT[0], v[1] - FLY_PIVOT[1]))
    return (pose[0] + r[0], pose[1] + r[1])


def fly_shot(p, frames=3):
    p.framedump(frames, frames)
    files = sorted((p.dir / "framedump").glob("*.png"))
    return FlyShot(files[-1]) if files else None


def run_shuttlefly(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlefly", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        # The set flight, on board. The server's end pose against the flight model here (20 ticks a second).
        mark = len(fly_log(0))
        p.command("script")
        start = wait_log("script start", mark, 10)
        done = wait_log("script done", mark, 15)
        if not start or not done:
            return [f"{case}: the set flight did not start or end"]
        want = fly_expected((float(start[1]), float(start[2]), float(start[3])), 0.05)
        got = [float(x) for x in done[1:6]]
        print(f"  {case}: flight end {got[0]:.3f},{got[1]:.3f} {got[2]:.2f} deg, model {want[0]:.3f},{want[1]:.3f} "
              f"{want[2]:.2f} deg; ticks {(float(done[0]) - float(start[0])) * 2:.0f}")
        if math.hypot(got[0] - want[0], got[1] - want[1]) > 0.05 or angle_diff(got[2], want[2]) > 0.5:
            fails.append(f"{case}: flight ended at {got[:3]}, the model gives {[round(x, 3) for x in want[:3]]}")
        if got[3] != 0 or got[4] != 0:
            fails.append(f"{case}: not stopped after the brake: speed {got[3]}, turn {got[4]}")
        end = (got[0], got[1], got[2])

        # On board after the flight: the ship upright, each beacon in view where the end pose puts it
        def board_check(shot):
            f = []
            nose, seat = shot.at("nose"), shot.at("mob")
            want_nose = shot.expect(FLY_SEAT, (23, 24))
            if nose is None or dist(nose, want_nose) > TOL_PX:
                f.append(f"nose at {nose}, want {want_nose} (ship upright)")
            blobs = shot.blobs("beacon")
            for b in FLY_BEACONS:
                v = fly_host_to_ship(end, b)
                if abs(v[0] - FLY_SEAT[0]) > 7.5 or abs(v[1] - FLY_SEAT[1]) > 7.5:
                    continue
                if 19.4 <= v[0] <= 26.6 and 19.4 <= v[1] <= 24.6:
                    continue  # under the ship
                w = shot.expect(FLY_SEAT, v)
                near = min(blobs, key=lambda c: dist(c, w)) if blobs else None
                if near is None or dist(near, w) > TOL_PX:
                    f.append(f"beacon {b} at {near}, want {w[0]:.1f},{w[1]:.1f}")
            return f

        shot, f = wait_fly(p, board_check)
        fails += [f"{case}: on board after the flight: {x}" for x in f]

        # The ship over host atoms on plane 5 (it is on plane 0): they do not show through it
        p.command("pose 30 22 30")
        over = (30, 22, 30)

        def board_over(shot):
            f = [f"{n} drawn ({shot.count(n)} px) under the ship" for n in ("hostobj", "hostmob") if shot.count(n)]
            nose = shot.at("nose")
            if nose is None or dist(nose, shot.expect(FLY_SEAT, (23, 24))) > TOL_PX:
                f.append("ship not upright on screen")
            return f

        shot, f = wait_fly(p, board_over)
        fails += [f"{case}: on board over host atoms: {x}" for x in f]
        if shot is not None:
            Path(p.dir / "shuttlefly_board_over.png").write_bytes(Path(shot.path).read_bytes())

        p.command("leave")

        def out_over(shot):
            f = [f"{n} drawn ({shot.count(n)} px) under the ship" for n in ("hostobj", "hostmob") if shot.count(n)]
            seat, want = shot.at("seat"), None
            if shot.at("mob") is not None:
                want = shot.expect(FLY_LEAVE, fly_ship_to_host(over, (23, 22)))
            if seat is None or want is None or dist(seat, want) > TOL_PX:
                f.append(f"seat at {seat}, want {want}")
            return f

        shot, f = wait_fly(p, out_over)
        fails += [f"{case}: outside, ship over host atoms: {x}" for x in f]
        if shot is not None:
            Path(p.dir / "shuttlefly_out_over.png").write_bytes(Path(shot.path).read_bytes())
            # The mouse finds the ship's seat there, not the host obj under it on a higher plane
            got = pick_at(p, shot, shot.at("seat"))
            if got.get("name") != "seat":
                fails.append(f"{case}: pick on the seat over the host obj gives {got}")
            # And the host mob at the ship's edge tile (31,22 is under ship tile 24,22)
            got = pick_at(p, shot, shot.expect(FLY_LEAVE, (31, 22)))
            if got.get("name") == "hostmob":
                fails.append(f"{case}: pick on the ship over the host mob gives {got}")

        # Ship away: the host atoms show (the check above can see them)
        p.command("pose 23 22 0")

        def out_away(shot):
            f = []
            for n, h in (("hostobj", (30, 22)), ("hostmob", (31, 22))):
                at = shot.at(n)
                want = shot.expect(FLY_LEAVE, h) if shot.at("mob") else None
                if at is None or want is None or dist(at, want) > TOL_PX:
                    f.append(f"{n} at {at}, want {want}")
            return f

        shot, f = wait_fly(p, out_away)
        fails += [f"{case}: outside, ship away: {x}" for x in f]

        # Key to pixel of a turn, on board (reported; machine load moves it)
        p.command("board")
        time.sleep(0.5)
        firsts = []
        for _ in range(3):
            p.command("pose 23 22 0")
            time.sleep(0.6)
            p.framedump(40, 40, "turnpulse")
            files = sorted((p.dir / "framedump").glob("*.png"))
            if len(files) > 1:
                firsts.append(float(files[1].stem.split("_")[1]))
            time.sleep(1.8)
        if firsts:
            firsts.sort()
            print(f"  {case}: key to first pixel of a turn {firsts[len(firsts) // 2]:.0f} ms (of {firsts})")
            if firsts[len(firsts) // 2] > 400:
                fails.append(f"{case}: key to first pixel {firsts} ms")
        p.command("pose 23 22 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def wait_fly(p, check, timeout=4.0):
    end = time.time() + timeout
    fails = ["no frame"]
    while time.time() < end:
        shot = fly_shot(p)
        if shot is not None and "mob" in shot.found:
            fails = check(shot)
            if not fails:
                return shot, []
        time.sleep(0.1)
    return (shot if "shot" in locals() else None), fails


# scenes/shuttledock
DOCK_COLOURS = {"mob": (255, 255, 255), "floor": (0x30, 0x50, 0xC0), "wall": (0x80, 0x88, 0x90),
                "shipdoor": (0x30, 0xB0, 0x60), "stationdoor": (0x90, 0x90, 0x30), "seat": (0xA0, 0x60, 0x20),
                "crate": (0xFF, 0x80, 0x00), "arrow": (0xF0, 0xC0, 0x00), "notch": (0xFF, 0x30, 0x30),
                "space": (0x10, 0x18, 0x28)}


DOCK_OUT = Path(__file__).resolve().parent.parent / "out" / "shuttledock"
DOCK_LEAVE = (12, 22)  # The player's station turf after "leave"
DOCK_STATUS_ROWS = 32  # The status text at the bottom of the map: it changes at the dock, so it is left out
DOCK_TOL = 24  # A pixel differs when a channel differs by more than this
DOCK_MAX_PX = 40  # Most differing pixels in a frame (of 608 x 576)


def dock_frames(p, command, frames=40):
    """The kept frames of a dump that runs the command as its clock starts, as RGB images, and their files. The
    first is a frame drawn before the command: a client that stalls at the dump's start (a frame of 100 ms or more)
    can draw the new state in the dump's first frame, and the dump then had no change in it (1 in 15 runs)."""
    p.framedump(1, 1)
    DOCK_OUT.mkdir(parents=True, exist_ok=True)
    before = DOCK_OUT / "_before.png"
    shot = sorted((p.dir / "framedump").glob("*.png"))
    out = []
    if shot:
        before.write_bytes(shot[-1].read_bytes())
        out.append((before, Image.open(before).convert("RGB")))
    p.framedump(frames, frames, command)
    files = sorted((p.dir / "framedump").glob("*.png"))
    for f in files:
        im = Image.open(f).convert("RGB")
        if len(out) == 1 and out[0][1].tobytes() == im.tobytes():
            continue  # The dump's first frame, the same as before
        out.append((f, im))
    return out


def frame_diff(a, b, mask=None):
    """Pixels of a and b (same size) that differ by more than DOCK_TOL in a channel, out of the status rows and
    mask (a set of excluded pixels as an L image, 255 = excluded)"""
    w, h = a.size
    pa, pb = a.load(), b.load()
    pm = mask.load() if mask is not None else None
    count = 0
    for y in range(0, h - DOCK_STATUS_ROWS):
        for x in range(w):
            if pm is not None and pm[x, y]:
                continue
            ca, cb = pa[x, y], pb[x, y]
            if abs(ca[0] - cb[0]) > DOCK_TOL or abs(ca[1] - cb[1]) > DOCK_TOL or abs(ca[2] - cb[2]) > DOCK_TOL:
                count += 1
    return count


def mob_centre(im):
    """The player's white box centre in a frame"""
    px = im.load()
    w, h = im.size
    pts = [(x, y) for y in range(h) for x in range(w) if px[x, y] == (255, 255, 255)]
    if not pts:
        return None
    xs, ys = [q[0] for q in pts], [q[1] for q in pts]
    return ((min(xs) + max(xs) + 1) / 2, (min(ys) + max(ys) + 1) / 2)


def turned(im, quarter):
    """The frame turned quarter times counterclockwise about the player, and the mask of what has no source (off the
    frame or from the status rows)"""
    centre = mob_centre(im)
    w, h = im.size
    band = Image.new("L", im.size, 0)
    band.paste(255, (0, h - DOCK_STATUS_ROWS, w, h))
    out = im.rotate(90 * quarter, center=centre, resample=Image.NEAREST, fillcolor=(255, 0, 255))
    mask = band.rotate(90 * quarter, center=centre, resample=Image.NEAREST, fillcolor=255)
    return out, mask


def dump_ms(frames):
    """The length of the dump the frames came from (its index.txt), in ms"""
    if not frames:
        return None
    index = frames[-1][0].parent / "index.txt"
    lines = index.read_text("utf-8").split("\n") if index.exists() else []
    last = [ln for ln in lines if ln.strip()]
    return last[-1].split()[1] if last else None


def keep_frames(label, frames):
    DOCK_OUT.mkdir(parents=True, exist_ok=True)
    if frames:
        (DOCK_OUT / f"{label}_first.png").write_bytes(frames[0][0].read_bytes())
        (DOCK_OUT / f"{label}_last.png").write_bytes(frames[-1][0].read_bytes())


def check_same(case, label, frames, quarter=0):
    """Each kept frame of a dock or undock is the first frame (quarter 0), or (on board, the view turns at the fold)
    either the first or the first turned quarter times; the last must be the turned one"""
    keep_frames(label, frames)
    if len(frames) < 2:  # The status text changes at a dock and an undock: a dump with one frame has none
        # What the server did (dock, undock, place results with world.time): for a failure seen 1 in 2 on one
        # machine and never in 9 runs here (SHUTTLE-7 follow-up)
        if frames:
            (DOCK_OUT / f"{label}_fail.png").write_bytes(frames[0][0].read_bytes())
        server = [ln.split("world.log: ", 1)[1] for ln in fly_log(0) if "world.log: " in ln
                  and ln.split("world.log: ", 1)[1].split(" ")[0] in ("docking", "undock", "dockpose", "forcedock")]
        return [f"{case}: {label}: {len(frames)} kept frames in {dump_ms(frames)} ms: the dump did not see the dock "
                f"or undock (server: {' | '.join(server[-4:])})"]
    first = frames[0][1]
    want_end, mask = turned(first, quarter) if quarter else (first, None)
    fails, worst = [], 0
    for f, im in frames[1:]:
        same = frame_diff(first, im)
        end = frame_diff(want_end, im, mask) if quarter else same
        worst = max(worst, min(same, end))
        if min(same, end) > DOCK_MAX_PX:
            fails.append(f"{case}: {label}: frame {f.name} differs in {same} px from the first frame"
                         + (f" and in {end} px from it turned {quarter * 90} degrees" if quarter else "")
                         + f" ({DOCK_OUT})")
            break
    last = frames[-1][1]
    if quarter and frame_diff(want_end, last, mask) > DOCK_MAX_PX:
        fails.append(f"{case}: {label}: the last frame is not the first turned {quarter * 90} degrees")
    print(f"  {case}: {label}: {len(frames)} kept frames, most differing pixels {worst}, first change at "
          f"{frames[1][0].stem.split('_')[1]} ms of {dump_ms(frames)} ms")
    return fails


def run_shuttledock(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttledock", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def settle():
        time.sleep(0.6)  # The ship's glide to a placed pose is a tick; the client has its states

    try:
        p.wait_ready()
        # From the station. A dock by the pilot (F): the final approach from a pose a little off ends docked, drawn
        # as the forced dock below draws it.
        p.command("leave")
        p.command("dockpose 0")
        p.command("pose 19.15 22.1 4")
        settle()
        approach = dock_frames(p, "dock", frames=400)
        keep_frames("station_approach", approach)
        p.command("undock")
        # The snapped ship and the docked ship are the same pixels; so is the undock
        for q in (0, 1):
            p.command(f"dockpose {q}")
            settle()
            frames = dock_frames(p, f"forcedock {q}")
            fails += check_same(case, f"station_dock{q}", frames)
            if q == 0:
                fails += check_docked_view(case, p)
                if approach and frames:
                    n = frame_diff(frames[-1][1], approach[-1][1])
                    print(f"  {case}: the approach's last frame differs from the forced dock in {n} px "
                          f"({len(approach)} kept frames)")
                    if n > DOCK_MAX_PX:
                        fails.append(f"{case}: the final approach ended drawn other than the forced dock: {n} px")
            fails += check_same(case, f"station_undock{q}", dock_frames(p, "undock"))

        # On board: at a dock at 90 degrees the view turns from the ship's angle to 0 in one frame, with no wrong
        # frame between; the undock does not move the view
        p.command("board")
        for q in (0, 1):
            p.command(f"dockpose {q}")
            settle()
            fails += check_same(case, f"board_dock{q}", dock_frames(p, f"forcedock {q}"), quarter=q)
            fails += check_same(case, f"board_undock{q}", dock_frames(p, "undock"))
        p.command("leave")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_shuttleheld(case, golden, odh, Probe, ProbeError):
    """scenes/shuttledock with dock_merge 0 (SS14 grids stage 4, the user's Q2 b): a dock holds the ship as its own
    grid, drawn as it is turned. From the station and on board, a dock at 0, 90, 180 and 270 degrees and the undock
    change no pixel (on board the view does not turn: nothing is re-laid), and the server reports the ship held at its
    angle on its own level. Held, from the station: clicks on its floor find the ship's turfs there, and a walk in
    through the dock and back out has no jump."""
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttledock", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.command("held 1")
        for where in ("leave", "board"):
            p.command(where)
            for q in (0, 1, 2, 3):
                p.command(f"dockpose {q}")
                time.sleep(0.6)
                fails += check_same(case, f"held_{where}_dock{q}", dock_frames(p, f"forcedock {q}"))
                mark = len(fly_log(0))
                p.command("report")
                tokens = wait_log("report ", mark, 3)
                print(f"  {case}: {where} dock at {q * 90}: report {tokens}")
                # report: x y angle speed angular_velocity docked ship_z (held: its own level, not 1)
                if not tokens or abs(float(tokens[2]) - q * 90) > 0.01 or tokens[5] != "1" or tokens[6] == "1":
                    fails.append(f"{case}: {where} dock at {q * 90}: not held turned on its own level: {tokens}")
                if where == "leave":
                    fails += held_picks(case, p, q)
                    fails += held_walk(case, p, q)
                    p.command("leave")
                    time.sleep(0.6)  # The jump back is drawn before the undock's first frame
                fails += check_same(case, f"held_{where}_undock{q}", dock_frames(p, "undock"))
        p.command("leave")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


HELD_PICKS = ((17, 22), (18, 21))  # Station places on the held ship's floor at every dock pose (no obj there)
HELD_KEYS = (4, 1, 8, 2)  # East, north, west, south: counterclockwise quarter turns


def shipat(p, x, y):
    mark = len(fly_log(0))
    p.command(f"shipat {x} {y}")
    got = wait_log("shipat", mark, 3)
    return got[0] if got else None


def held_picks(case, p, q):
    """From the station, a click on the held ship's floor finds the ship turf the server has at that place"""
    fails = []
    shot = last_dump(p)
    for x, y in HELD_PICKS:
        want = shipat(p, x, y)
        got = pick_at(p, shot, shot.expect(DOCK_LEAVE, (x, y))).get("atom")
        print(f"  {case}: held at {q * 90}: pick at station {x},{y}: {got}, server {want}")
        if not want or want.endswith(",1") or got != f"turf:{want}":
            fails.append(f"{case}: held at {q * 90}: pick at station {x},{y} gives {got}, want the ship's turf:{want}")
    return fails


def held_walk(case, p, q):
    """A walk from the station through the dock onto the held ship and back: the drawn player stays on the server's
    path with no jump (walk_cases.film_desync)"""
    from walk_cases import film_desync, wait_drawn_at, where, TURN_STEP_DEG
    fails = []
    inside = shipat(p, 18, 22)
    key_out = HELD_KEYS[(2 - q) % 4]  # The station's west in the ship's frame
    for label, put, at, key in (("in", "13 22 1", (13, 22), 4), ("out", (inside or "").replace(",", " "), (18, 22), key_out)):
        p.command(f"put {put}")
        where(p)
        if not wait_drawn_at(p, *at):
            fails.append(f"{case}: held at {q * 90}: walk {label}: the player is not drawn at the start place {at}")
        got = film_desync(p, f"hold {key} 4", label=f"held {q * 90} {label}")
        w = where(p)
        on_ship = bool(w) and int(w[2]) != 1
        print(f"  {case}: held at {q * 90}: walk {label}: {got} px, ends at {w[:3] if w else None}")
        if not got or max(got["off"], got["back"], got["jump"], got["end"]) > 8 or got["turn"] > TURN_STEP_DEG:
            fails.append(f"{case}: held at {q * 90}: walk {label} across the seam: {got} px (want each at most 8, "
                         f"turn at most {TURN_STEP_DEG})")
        if on_ship != (label == "in"):
            fails.append(f"{case}: held at {q * 90}: walk {label} ends at {w[:3] if w else None}")
    return fails


def check_docked_view(case, p):
    """Docked at 0 degrees (the ship x 16-22, y 20-24, its west door at 16,22 by the station door at 15,22): the
    station player sees into the ship through the doors and not through its walls. Each tile of a box round the ship
    is drawn (not black) where the server's view() has it, black where not. A click on a ship floor tile gives that
    turf with host coordinates."""
    fails = []
    box = (14, 17, 25, 27)
    mark = len(fly_log(0))
    p.command(f"viewlog {box[0]} {box[1]} {box[2]} {box[3]}")
    rows = wait_log("viewlog", mark, 5)
    if not rows:
        return [f"{case}: no viewlog from the server"]
    files = sorted((p.dir / "framedump").glob("*.png"))
    shot = Shot(files[-1])
    im = Image.open(files[-1]).convert("RGB")
    seen = hidden = 0
    for i, row in enumerate(rows):
        y = box[3] - i
        for j, ch in enumerate(row):
            x = box[0] + j
            px, py = shot.expect(DOCK_LEAVE, (x, y))
            if not (0 <= px < im.size[0] and 0 <= py < im.size[1] - DOCK_STATUS_ROWS):
                continue
            drawn = im.getpixel((int(px), int(py))) != (0, 0, 0)
            if ch == "1":
                seen += 1
            else:
                hidden += 1
            if drawn != (ch == "1"):
                fails.append(f"{case}: docked, from the station: tile {x},{y} is {'drawn' if drawn else 'black'}, "
                             f"the server's view() {'has' if ch == '1' else 'has not'} it")
    print(f"  {case}: docked view from the station: {seen} tiles seen, {hidden} hidden, {len(fails)} wrong")
    if seen < 10 or hidden < 10:
        fails.append(f"{case}: docked view: {seen} seen and {hidden} hidden tiles is too few to check")
    got = pick_at(p, shot, shot.expect(DOCK_LEAVE, (18, 22)))
    if got.get("atom") != "turf:18,22,1":
        fails.append(f"{case}: pick on the docked ship's floor at 18,22 gives {got}, want turf:18,22,1")
    return fails[:8]


# scenes/shuttlecrash (stage 6: collision and bounce)
CRASH_OUT = Path(__file__).resolve().parent.parent / "out" / "shuttlecrash"
CRASH_SHIPDOOR = (0x30, 0xB0, 0x60)
CRASH_STATIONDOOR = (0x90, 0x90, 0x30)
CRASH_JUMP_PX = 3  # Most a drawn edge may go back in a frame: the bounce (0.64 px a frame at 12 t/s), the glide that catches up a tick at twice that after the hit, 1 px rounding
CRASH_SPEED = 12  # tiles/s: 0.6 tiles a tick at 20 ticks a second


def colour_edge(im, colour, row, rightmost):
    """x of the leftmost (or rightmost) pixel of a colour in a band of rows round row"""
    px = im.load()
    w, h = im.size
    xs = [x for y in range(max(0, row - 6), min(h, row + 7)) for x in range(w) if px[x, y] == colour]
    if not xs:
        return None
    return max(xs) if rightmost else min(xs)


def crash_film(p, label, command, frames=50):
    """Frames of a dump that runs the command as its clock starts: [(ms, image)]; first, contact, last kept"""
    p.framedump(frames, frames, command)
    files = sorted((p.dir / "framedump").glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    out = [(float(f.stem.split("_")[1]), Image.open(f).convert("RGB"), f) for f in files]
    CRASH_OUT.mkdir(parents=True, exist_ok=True)
    for old in CRASH_OUT.glob(f"{label}_*.png"):
        old.unlink()
    return out


def check_crash(case, label, film, on_board):
    """The ship's west door against the station door, each frame: never drawn over it, and no edge that goes back
    more than CRASH_JUMP_PX in a frame (a ship drawn into the wall and put back)"""
    fails = []
    if len(film) < 10:
        return [f"{case}: {label}: {len(film)} kept frames"]
    row = int(mob_centre(film[0][1])[1]) if on_board else None
    gaps, mobs = [], []
    for ms, im, f in film:
        centre = mob_centre(im)
        if centre is None:
            continue
        r = row if on_board else int(centre[1])
        ship = colour_edge(im, CRASH_SHIPDOOR, r, rightmost=False)
        # The door's right edge from its left one: a ship drawn over the wall covers the right edge
        station = colour_edge(im, CRASH_STATIONDOOR, r, rightmost=False)
        if ship is None or station is None:
            continue
        station += 31
        gaps.append((ms, ship - station - 1, ship, station, f))
        mobs.append(centre)
    if len(gaps) < 10:
        return [f"{case}: {label}: the doors are in {len(gaps)} frames only"]
    closest = min(gaps, key=lambda g: g[1])
    near = [f"{g[0]:.0f}:{g[1]}" for g in gaps if abs(g[0] - closest[0]) <= 120]
    print(f"  {case}: {label}: gap px by ms near the contact: {' '.join(near)}")
    (CRASH_OUT / f"{label}_first.png").write_bytes(gaps[0][4].read_bytes())
    (CRASH_OUT / f"{label}_contact.png").write_bytes(closest[4].read_bytes())
    (CRASH_OUT / f"{label}_last.png").write_bytes(gaps[-1][4].read_bytes())
    if closest[1] < 0:
        fails.append(f"{case}: {label}: the ship is drawn {-closest[1]} px into the station wall at {closest[0]:.0f} ms ({CRASH_OUT})")
    # The edge that moves: the ship's from outside, the station's on board
    moving = [(g[0], g[3] if on_board else g[2]) for g in gaps]
    sign = 1 if on_board else -1  # On board the station comes in from the left (x grows), outside the ship goes left
    back = [(moving[i][0], sign * (moving[i - 1][1] - moving[i][1])) for i in range(1, len(moving))]
    worst = max(back, key=lambda b: b[1])
    if worst[1] > CRASH_JUMP_PX:
        fails.append(f"{case}: {label}: the drawn ship jumps back {worst[1]} px in a frame at {worst[0]:.0f} ms ({CRASH_OUT})")
    if on_board:
        spread = max(dist(m, mobs[0]) for m in mobs)
        if spread > 0.5:
            fails.append(f"{case}: {label}: the player moves {spread:.1f} px on screen (camera not steady)")
    print(f"  {case}: {label}: {len(film)} kept frames, closest gap {closest[1]} px at {closest[0]:.0f} ms, "
          f"most back in a frame {worst[1]} px" + (f", player still within {max(dist(m, mobs[0]) for m in mobs):.1f} px" if on_board else ""))
    return fails


def crash_report(after):
    got = wait_log("report", after, 5)
    return [float(x) for x in got[:8]] if got else None


def run_shuttlebounce(case, golden, odh, Probe, ProbeError):
    """scenes/shuttlecrash. The ship flies west at CRASH_SPEED into the station's east wall, filmed from the station
    and on board: never drawn in the wall, no jump back, the camera on board steady; the server stops it at the face
    and it bounces at a tenth of the speed. A slow approach (0.4 t/s) touches the wall by the door, stops, and docks with dock(). A hit
    on the red wall at 6 t/s breaks it; the crew mob is thrown."""
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlecrash", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        for label, board in (("outside", False), ("board", True)):
            p.command("board" if board else "leave")
            mark = len(fly_log(0))
            p.command("crash 21.1 22 0 0 0")  # Gap 2.1: the contact falls mid-tick
            wait_log("crash", mark, 5)
            time.sleep(0.3)  # The placed pose reaches the client (a tick); no state to wait on in the frame
            mark = len(fly_log(0))
            fails += check_crash(case, label, crash_film(p, label, f"crash 21.1 22 0 -{CRASH_SPEED} 0", frames=70), board)
            p.command("report")
            r = crash_report(mark)
            if r is None:
                fails.append(f"{case}: {label}: no report")
            else:
                # West face (pivot - 3.5) at the wall face 15.5 or back from it; bouncing east at a tenth of the speed
                print(f"  {case}: {label}: server after the film: x {r[0]:.3f}, velocity {r[3]:.3f},{r[4]:.3f}, time {r[7]}")
                if r[0] - 3.5 < 15.5 - 0.01:
                    fails.append(f"{case}: {label}: server pose {r[0]:.3f}: in the wall")
                # Restitution 0.1. Damping of 0.05 a second takes 0.05 off for each tile flown since, however long the film
                speed = r[3] + 0.05 * (r[0] - 3.5 - 15.5)
                if not 0.08 * CRASH_SPEED <= speed <= 0.1 * CRASH_SPEED or abs(r[4]) > 0.01:
                    fails.append(f"{case}: {label}: velocity off the wall {speed:.3f},{r[4]:.3f}, want {0.08 * CRASH_SPEED:.2f}-{0.1 * CRASH_SPEED:.2f},0")

        # Slow approach by the door, touch, dock (SS14: docking airlocks are fixtures, ships touch and dock)
        mark = len(fly_log(0))
        p.command("crash 19.6 22 0 -0.4 0")
        touch = wait_log("impact turf", mark, 5)
        time.sleep(0.2)  # A tick for the stop
        p.command("report")
        r = crash_report(mark)
        if not touch or r is None:
            fails.append(f"{case}: slow approach: no touch ({touch}) or report")
        else:
            if abs(r[0] - 19.0) > 0.01 or abs(r[3]) > 1e-3:
                fails.append(f"{case}: slow approach: at {r[0]:.4f} moving {r[3]:.4f}, want at rest at 19.0 (touching)")
            mark = len(fly_log(0))
            p.command("dock")
            if not wait_log("docking", mark, 3):
                fails.append(f"{case}: slow approach: dock() refused ({wait_log('dock refused', mark, 0.5)})")
            else:
                end = time.time() + 3
                docked = False
                while time.time() < end and not docked:
                    m2 = len(fly_log(0))
                    p.command("report")
                    r = crash_report(m2)
                    docked = r is not None and r[6] == 1
                    time.sleep(0.2)
                if not docked:
                    fails.append(f"{case}: slow approach: not docked after the approach")
                print(f"  {case}: slow approach touched at 19.0, docked {docked}")
                p.command("undock")

        # The red wall at 6 t/s: broken, the ship goes on; the crew is thrown
        mark = len(fly_log(0))
        p.command("crash 38 22 0 6 0")
        broke = wait_log("broke", mark, 3)
        thrown = wait_log("thrown", mark, 3)
        if not broke:
            fails.append(f"{case}: the red wall did not break at 6 t/s")
        if not thrown:
            fails.append(f"{case}: the crew was not thrown")
        print(f"  {case}: red wall broke at {broke}, crew thrown {thrown}")
        p.command("stop")
        p.command("leave")
        fails += check_hull_edge(case, p)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def check_hull_edge(case, p):
    """A ship turned 17 degrees over the station's grey floor, seen from the station: no black pixel on the floor.
    The erase under the ship reached the hull's outer edge pixels, where the turned tiles (nearest sampling) can take
    a clear texel: a broken black line along the hull and black corner pixels."""
    mark = len(fly_log(0))
    p.command("seeturfs 1")  # SHUTTLE-7: the hull shades the floor behind it; this looks at the erase only
    p.command("crash 9 21 17 0 0")
    wait_log("crash", mark, 5)
    end = time.time() + 4
    black, shot = None, None
    while time.time() < end:
        files = (p.framedump(3, 3) or True) and sorted((p.dir / "framedump").glob("*.png"))
        im = Image.open(files[-1]).convert("RGB")
        centre = mob_centre(im)
        if centre is None:
            time.sleep(0.1)
            continue
        # The floor, x 4-14 and y 16-28, from the player's tile 12,22 (32 px tiles)
        x0, x1 = int(centre[0] + (3.5 - 12) * 32), int(centre[0] + (14.5 - 12) * 32)
        y0, y1 = int(centre[1] - (28.5 - 22) * 32), int(centre[1] - (15.5 - 22) * 32)
        px = im.load()
        ship = sum(1 for y in range(y0, y1, 4) for x in range(x0, x1, 4) if px[x, y] == CRASH_SHIPDOOR)
        black = sum(1 for y in range(y0, y1) for x in range(x0, x1) if px[x, y] == (0, 0, 0))
        shot = files[-1]
        if ship > 0:  # The placed ship is drawn there
            break
        time.sleep(0.1)
    p.command("seeturfs 0")
    if shot is not None:
        CRASH_OUT.mkdir(parents=True, exist_ok=True)
        (CRASH_OUT / "hull_edge_17.png").write_bytes(shot.read_bytes())
    print(f"  {case}: ship at 17 degrees over the floor: {black} black pixels on it")
    if black:
        return [f"{case}: {black} black pixels on the floor along the turned hull ({CRASH_OUT})"]
    return []


# scenes/shuttlecorner (SHUTTLE-8)
CORNER_COLOURS = {"mob": (255, 255, 255), "hostfloor": (0x20, 0xC0, 0x40), "shipfloor": (0x30, 0x50, 0xC0),
                  "wall": (0x90, 0x90, 0x90)}
CORNER_CENTRE = (3.5, 3)  # Pivot of the ship's turfs 2,2 to 5,4
CORNER_MOB_HOST = (12, 3)
CORNER_MOB_SHIP = (3, 3)
# Ship tile, the offset of a point in its clear half, and what shows there: the host floor, or the ship floor under NE
CORNER_POINTS = {"sw": ((2, 2), (-0.25, -0.25), "hostfloor"), "se": ((5, 2), (0.25, -0.25), "hostfloor"),
                 "nw": ((2, 4), (-0.25, 0.25), "hostfloor"), "ne": ((5, 4), (0.25, 0.25), "shipfloor")}
CORNER_OUT = Path(__file__).resolve().parent.parent / "out" / "shuttlecorner"


def corner_check(pose_, board):
    def ship_point(v):
        return v if board else (
            pose_[0] + rot(pose_[2], (v[0] - CORNER_CENTRE[0], v[1] - CORNER_CENTRE[1]))[0],
            pose_[1] + rot(pose_[2], (v[0] - CORNER_CENTRE[0], v[1] - CORNER_CENTRE[1]))[1])

    def check(shot):
        eye = CORNER_MOB_SHIP if board else CORNER_MOB_HOST
        fails = []
        for name, (tile, off, want) in CORNER_POINTS.items():
            for part, (dx, dy), colour in (("clear half", off, want), ("wall half", (-off[0], -off[1]), "wall")):
                x, y = shot.expect(eye, ship_point((tile[0] + dx, tile[1] + dy)))
                got = shot.px[int(round(x)), int(round(y))]
                if got != CORNER_COLOURS[colour]:
                    fails.append(f"{name} corner {part}: {got}, want {colour} {CORNER_COLOURS[colour]}")
        return fails
    return check


def corner_picks(p, shot, pose_, board):
    """SHUTTLE-6: the mouse in a corner's clear half finds the host floor there (NE: its own underlay, the ship
    turf); in its wall half the ship's wall turf"""
    eye = CORNER_MOB_SHIP if board else CORNER_MOB_HOST
    fails = []
    for name, (tile, off, want) in CORNER_POINTS.items():
        for part, (dx, dy) in (("clear half", off), ("wall half", (-off[0], -off[1]))):
            v = (tile[0] + dx, tile[1] + dy)
            r = rot(pose_[2], (v[0] - CORNER_CENTRE[0], v[1] - CORNER_CENTRE[1]))
            host = world_tile((pose_[0] + r[0], pose_[1] + r[1]))
            on_ship = part == "wall half" or want == "shipfloor"
            expect = f"turf:{tile[0]},{tile[1]},2" if on_ship else f"turf:{host[0]},{host[1]},1"
            x, y = rt_point(p, shot, *shot.expect(eye, v if board else (pose_[0] + r[0], pose_[1] + r[1])))
            got = p.pick(round(x), round(y)).get("atom")
            if got != expect:
                fails.append(f"{name} corner {part}: pick {got}, want {expect}")
    return fails


def run_shuttlecorner(case, golden, odh, Probe, ProbeError):
    """SHUTTLE-8: diagonal hull corners of a ship flying over a floor show that floor in their clear half (no
    underlay), from the host at 0 and 30 degrees and on board at 30; a corner with an underlay shows the underlay."""
    global COLOURS
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlecorner", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    old, COLOURS = COLOURS, CORNER_COLOURS
    try:
        p.wait_ready()
        CORNER_OUT.mkdir(parents=True, exist_ok=True)
        for board, a in ((False, 0), (False, 30), (True, 30)):
            if board:
                p.command("board")
            pose_ = (12, 6.5, a)
            p.command(f"pose {pose_[0]} {pose_[1]} {pose_[2]}")
            shot, f = wait_shot(p, corner_check(pose_, board), timeout=3)
            where = "on board" if board else "from the host"
            fails += [f"{case}: {where}, {a} degrees: {x}" for x in f]
            files = sorted((p.dir / "framedump").glob("*.png"))
            if files:
                (CORNER_OUT / f"{'board' if board else 'host'}_{a}.png").write_bytes(files[-1].read_bytes())
            if shot is not None:
                fails += [f"{case}: {where}, {a} degrees, mouse: {x}" for x in corner_picks(p, shot, pose_, board)]
        p.command("leave")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        COLOURS = old
    return fails
