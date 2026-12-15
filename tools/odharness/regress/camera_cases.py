"""SHUTTLE-5: the camera in flight (scenes/shuttlefly). Films of frame dumps while the ship drifts, turns and speeds
up, on board and from the station. On board the ship must stay still on the screen and the host move smoothly; from
the station the player stays still and the ship moves smoothly. Smooth: each frame's place is on a line (or turn) at
the flight's speed within a pixel, and never a step back.
"""
import math, os, time
from pathlib import Path

import numpy as np
from PIL import Image

from shuttle_cases import fly_log, wait_log

OUT = Path(__file__).resolve().parent.parent / "out" / "shuttlecam"
C = {"mob": (255, 255, 255), "nose": (0xF0, 0xE0, 0x00), "hostobj": (0xE0, 0x00, 0xE0),
     "hostmob": (0x00, 0xE0, 0xE0), "seat": (0xA0, 0x60, 0x20), "crate": (0xFF, 0x80, 0x00)}
STILL_PX = 0.75  # Most a still thing may move on the screen
LINE_PX = 1.25  # Most a moving thing may be off its line (whole pixels: 0.5 rounding, and the clock of the frame)
BACK_PX = 0.6  # A step against the motion more than this is a step back


def centre(frame, colour, tol=0):
    arr, key = frame
    if tol:
        d = np.abs(arr.astype(np.int16) - np.array(colour, np.int16)).max(axis=2)
        ys, xs = np.nonzero(d <= tol)
    else:
        ys, xs = np.nonzero(key == (colour[0] << 16 | colour[1] << 8 | colour[2]))
    if len(xs) < 20:
        return None
    # Only the pixels near the median: edges of turned sprites can blend to the colour elsewhere
    near = (np.abs(xs - np.median(xs)) <= 24) & (np.abs(ys - np.median(ys)) <= 24)
    if near.sum() < 20:
        return None
    return float(xs[near].mean()), float(ys[near].mean())


def film(p, label, command, frames=90):
    """[(ms, array)] of each kept frame of a dump that runs the command as its clock starts"""
    p.framedump(frames, frames, command)
    files = sorted((p.dir / "framedump").glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    OUT.mkdir(parents=True, exist_ok=True)
    out = []
    for f in files:
        a = np.asarray(Image.open(f).convert("RGB"))
        key = a[:, :, 0].astype(np.int32) << 16 | a[:, :, 1].astype(np.int32) << 8 | a[:, :, 2]
        out.append((float(f.stem.split("_")[1]), (a, key)))
    if os.environ.get("CAM_KEEP"):  # All frames, to look at
        keep = OUT / label
        keep.mkdir(exist_ok=True)
        for old in keep.glob("*.png"):
            old.unlink()
        for f in files:
            (keep / f.name).write_bytes(f.read_bytes())
    if files:
        (OUT / f"{label}_first.png").write_bytes(files[0].read_bytes())
        (OUT / f"{label}_last.png").write_bytes(files[-1].read_bytes())
    return out


def track(frames, name, tol=0):
    return [(ms, c) for ms, a in frames if (c := centre(a, C[name], tol)) is not None]


def spread(points):
    if not points:
        return 99.0
    x0, y0 = points[0][1]
    return max(math.hypot(c[0] - x0, c[1] - y0) for _, c in points)


def line_check(points, skip_ms=300):
    """Fit a line (place against time) to the points after skip_ms (the glide into steady flight) and give the
    largest distance off it, the largest step back along it, and the speed in px/s"""
    pts = [(ms, c) for ms, c in points if ms >= points[0][0] + skip_ms] if points else []
    if len(pts) < 8:
        return None
    t = np.array([ms for ms, _ in pts]) / 1000.0
    xy = np.array([c for _, c in pts])
    A = np.vstack([t, np.ones_like(t)]).T
    kx, _ = np.linalg.lstsq(A, xy[:, 0], rcond=None)[0:2]
    ky, _ = np.linalg.lstsq(A, xy[:, 1], rcond=None)[0:2]
    fit = np.column_stack([A @ kx, A @ ky])
    off = float(np.hypot(*(xy - fit).T).max())
    v = np.array([kx[0], ky[0]])
    speed = float(np.hypot(*v))
    u = v / speed if speed > 0 else v
    along = xy @ u
    back = float(max(0.0, (along[:-1] - along[1:]).max())) if speed > 0 else 0.0
    return off, back, speed


def angle_check(frames, a, b, skip_ms=300):
    """Screen angle of a -> b per frame: largest distance off a steady turn (degrees) and largest turn back"""
    pts = []
    for ms, arr in frames:
        ca, cb = centre(arr, C[a], 40), centre(arr, C[b], 40)
        if ca and cb:
            pts.append((ms, math.degrees(math.atan2(-(cb[1] - ca[1]), cb[0] - ca[0]))))
    pts = [q for q in pts if q[0] >= pts[0][0] + skip_ms] if pts else []
    if len(pts) < 8:
        return None
    t = np.array([q[0] for q in pts]) / 1000.0
    ang = np.unwrap(np.radians([q[1] for q in pts]))
    k = np.polyfit(t, ang, 1)
    off = float(np.degrees(np.abs(ang - np.polyval(k, t)).max()))
    d = np.diff(ang) * np.sign(k[0])
    back = float(np.degrees(max(0.0, -d.min())))
    return off, back, float(np.degrees(k[0]))


def run_film(case, p, label, setup, command, still, moving, turn=None, frames=80):
    """One film: a still thing and a moving thing (and a turning pair). Gives fails and a line of numbers."""
    for c in setup:
        p.command(c)
    time.sleep(0.4)  # The placed pose reaches the client (a tick and the glide); nothing to wait on in the frame
    fr = film(p, label, command, frames)
    fails = []
    if os.environ.get("CAM_KEEP"):
        with open(OUT / f"{label}.tsv", "w") as f:  # Per frame: ms and each colour's centre
            for ms, a in fr:
                cols = [centre(a, C[n], 40) for n in C]
                f.write(f"{ms:.1f}\t" + "\t".join("-" if c is None else f"{c[0]:.2f},{c[1]:.2f}" for c in cols) + "\n")
    s = spread(track(fr, still))
    msg = f"  {case}: {label}: {len(fr)} frames, {still} moves {s:.2f} px"
    if s > STILL_PX:
        fails.append(f"{case}: {label}: {still} moves {s:.2f} px on the screen (want still)")
    if moving:
        r = line_check(track(fr, moving))
        if r is None:
            fails.append(f"{case}: {label}: {moving} not in enough frames")
        else:
            off, back, speed = r
            msg += f"; {moving} {speed:.1f} px/s, off its line {off:.2f} px, back {back:.2f} px"
            if off > LINE_PX:
                fails.append(f"{case}: {label}: {moving} off its line by {off:.2f} px (uneven)")
            if back > BACK_PX:
                fails.append(f"{case}: {label}: {moving} steps back {back:.2f} px")
    if turn:
        r = angle_check(fr, *turn)
        if r is None:
            fails.append(f"{case}: {label}: turn of {turn} not seen")
        else:
            off, back, rate = r
            msg += f"; turn {rate:.1f} deg/s, off {off:.2f} deg, back {back:.2f} deg"
            if off > 1.0:
                fails.append(f"{case}: {label}: turn off steady by {off:.2f} deg")
            if back > 0.3:
                fails.append(f"{case}: {label}: turns back {back:.2f} deg")
    print(msg)
    return fails


def films(case, p):
    """A busy server (each third tick 80 ms), so states come at uneven times, as in a full game"""
    fails = []
    p.command("lag 160 3")
    # On board, a turned ship at a slow drift off whole pixels (the host drawn turned); the host obj at 30,22 in view
    fails += run_film(case, p, "board_drift", ["board", "pose 25.3 20.2 30"], "drift -0.93 0.37 0", "nose", "hostobj")
    # On board, a turn about the player's seat (the ship's pivot): the host turns about the player
    fails += run_film(case, p, "board_turn", ["board", "pose 25.3 21.2 10"], "drift 0 0 12", "nose", None,
                      turn=("mob", "hostobj"))
    # On board, speeding up from rest
    fails += run_film(case, p, "board_accel", ["board", "pose 25.3 20.2 90"], "thrust 1 0 0 20", "nose", None, frames=50)
    # From the station: the ship drifts by and turns, the player still
    fails += run_film(case, p, "out_drift", ["watch 23 15", "pose 20.3 19.2 0"], "drift 0.93 0.37 0", "mob", "nose")
    fails += run_film(case, p, "out_turn", ["watch 23 15", "pose 20.3 19.2 0"], "drift 0 0 12", "mob", None,
                      turn=("crate", "nose"))
    p.command("lag 0 1")
    p.command("stop")
    p.command("board")
    return fails


SEAT = (23, 22)  # The player's ship turf, the ship's pivot
HOSTOBJ = (30, 22)
NOSE = (23, 24)
CRATE = (21, 21)


def last_frame(p):
    p.framedump(3, 3)
    files = sorted((p.dir / "framedump").glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    a = np.asarray(Image.open(files[-1]).convert("RGB"))
    key = a[:, :, 0].astype(np.int32) << 16 | a[:, :, 1].astype(np.int32) << 8 | a[:, :, 2]
    return (a, key), files[-1]


def rot(a, v):
    c, s = math.cos(math.radians(a)), math.sin(math.radians(a))
    return (v[0] * c - v[1] * s, v[0] * s + v[1] * c)


def calibrate(p, frame):
    """Window pixel to the probe's pick pixel: the player's sprite in both (upright, 32 px)"""
    mob = next(x for x in p.screen()["sprites"] if x.get("icon_state") == "mob" and not x.get("screen"))
    c = centre(frame, C["mob"])
    return float(mob["x"]) + float(mob["w"]) / 2 - c[0], float(mob["y"]) + float(mob["h"]) / 2 - c[1]


def wait_winget(p, elem, prop, timeout=3.0):
    """True when the property reads true (a verb's winset comes back from the server), else the last value"""
    end = time.time() + timeout
    while True:
        got = p.winget(elem, prop)
        if str(got.get("value", got) if isinstance(got, dict) else got).lower() in ("true", "1"):
            return True
        if time.time() > end:
            return got
        time.sleep(0.1)


def server_camera(p, want, timeout=3.0):
    """od_shuttle_camera() of the player as the server reads it (scene verb camread), once it is want or at the end"""
    got, end = None, time.time() + timeout
    while time.time() < end:
        mark = len(fly_log(0))
        p.command("camread")
        line = wait_log("camread ", mark, 2)
        got = int(float(line[0])) if line else None
        if got == want:
            break
        time.sleep(0.1)
    return got


def world_up(case, p):
    """World up (set by the game's winset on the menu id): north up, the ship turns on the screen about the player;
    the host stays still in a turn and is where the world puts it; the HUD does not turn; the mouse finds what is
    drawn; the setting can be locked; back to ship up."""
    fails = []
    p.command("lag 0 1")
    p.command("board")
    p.command("pose 25.3 20.2 0")
    time.sleep(0.4)  # The placed pose reaches the client; nothing to wait on in the frame
    frame, _ = last_frame(p)
    off = calibrate(p, frame)
    p.command("camera world")
    p.command("pose 25.3 20.2 30")
    got = wait_winget(p, "opendream_shuttlecam_world", "is-checked")
    if got is not True:
        fails.append(f"{case}: winset of opendream_shuttlecam_world: is-checked {got}")
    if server_camera(p, 1) != 1:
        fails.append(f"{case}: world up: od_shuttle_camera() on the server is not 1 (the game cannot turn the keys)")
    time.sleep(0.4)
    frame, f = last_frame(p)
    (OUT / "world_up_30.png").write_bytes(f.read_bytes())
    mob = centre(frame, C["mob"])
    pose = (25.3, 20.2, 30)

    def want(world):
        return mob[0] + (world[0] - pose[0]) * 32, mob[1] - (world[1] - pose[1]) * 32

    places = {"hostobj": HOSTOBJ, "hostmob": (31, 22)}
    for name, ship in (("nose", NOSE), ("crate", CRATE)):
        r = rot(30, (ship[0] - SEAT[0], ship[1] - SEAT[1]))
        places[name] = (pose[0] + r[0], pose[1] + r[1])
    for name, at in places.items():
        got_at, w = centre(frame, C[name], 40), want(at)
        if got_at is None or math.hypot(got_at[0] - w[0], got_at[1] - w[1]) > 3:
            fails.append(f"{case}: world up at 30 degrees: {name} at {got_at}, want {w[0]:.1f},{w[1]:.1f}")
    # The HUD (status text, screen_loc 1,1) is not turned: its pixels stay in the bottom rows
    a = frame[0]
    text = np.nonzero(np.abs(a.astype(np.int16) - 0xD8).max(axis=2) <= 8)[0]
    if len(text) < 20 or text.min() < a.shape[0] - 40:
        fails.append(f"{case}: world up: status text rows {text.min() if len(text) else None}-{text.max() if len(text) else None} (turned?)")
    # Mouse: picks, a click (icon-x/y of the upright host obj and of the turned nose), the right-click menu
    for name in ("hostobj", "nose", "crate"):
        at = places[name]
        w = want(at)
        got_pick = p.pick(round(w[0] + off[0]), round(w[1] + off[1]))
        name_got = got_pick.get("name") or got_pick.get("atom")
        if name not in str(name_got) and not (name == "nose" and "turf" in str(got_pick.get("atom"))):
            fails.append(f"{case}: world up: pick on {name} gives {got_pick}")
    w = want((HOSTOBJ[0] + 0.25, HOSTOBJ[1] + 0.25))
    mark = len(fly_log(0))
    p.press(round(w[0] + off[0]), round(w[1] + off[1]))
    p.release(round(w[0] + off[0]), round(w[1] + off[1]))
    click = wait_log("click hostobj", mark, 3)
    prm = dict(kv.split("=", 1) for kv in click[0].split(";") if "=" in kv) if click else {}
    print(f"  {case}: world up: click on the host obj: icon-x {prm.get('icon-x')} icon-y {prm.get('icon-y')}")
    if not click or abs(int(prm.get("icon-x", 0)) - 25) > 1 or abs(int(prm.get("icon-y", 0)) - 25) > 1:
        fails.append(f"{case}: world up: click on the host obj: {click}, want icon-x/y 25,25")
    # 8 px along the ship's own x from the nose's centre: icon-x 25, icon-y 17
    r = rot(30, (NOSE[0] - SEAT[0] + 0.25, NOSE[1] - SEAT[1]))
    w = want((pose[0] + r[0], pose[1] + r[1]))
    time.sleep(0.3)  # Past the double click time of the click above
    mark = len(fly_log(0))
    p.press(round(w[0] + off[0]), round(w[1] + off[1]))
    p.release(round(w[0] + off[0]), round(w[1] + off[1]))
    click = wait_log("click nose", mark, 3)
    prm = dict(kv.split("=", 1) for kv in click[0].split(";") if "=" in kv) if click else {}
    print(f"  {case}: world up: click on the turned nose: icon-x {prm.get('icon-x')} icon-y {prm.get('icon-y')}")
    if not click or abs(int(prm.get("icon-x", 0)) - 25) > 1 or abs(int(prm.get("icon-y", 0)) - 16.5) > 1.5:
        fails.append(f"{case}: world up: click on the nose: {click}, want icon-x/y 25,16-17")
    w = want(HOSTOBJ)
    items = p.context(round(w[0] + off[0]), round(w[1] + off[1])).get("items") or []
    p.context_close()
    if "hostobj" not in items:
        fails.append(f"{case}: world up: right-click menu on the host obj: {items}")

    # At 45 degrees the turned screen's corners reach past the eye's sight square (view 9: 10.5 tiles; corners 13.4):
    # with the ship's walls see-through the host is seen all round, so no black anywhere on the map
    # The beacon at 36,44 is then 8.5,8.5 tiles from the player: in the screen's corner, past the square
    p.command("clearwalls 1")
    p.command("plainsight 1")
    p.command("pose 27.5 35.5 45")
    time.sleep(0.4)
    frame, f = last_frame(p)
    (OUT / "world_up_45.png").write_bytes(f.read_bytes())
    mob = centre(frame, C["mob"])
    corner = (round(mob[0] + 8.5 * 32), round(mob[1] - 8.5 * 32))
    a = frame[0]
    patch = a[max(0, corner[1] - 8):corner[1] + 8, max(0, corner[0] - 8):min(a.shape[1], corner[0] + 8)]
    green = int(((patch[:, :, 0] < 30) & (patch[:, :, 1] > 140) & (patch[:, :, 2] < 30)).sum())
    print(f"  {case}: world up at 45 degrees: beacon in the screen's corner {green} of {patch.shape[0] * patch.shape[1]} px green")
    if green < patch.shape[0] * patch.shape[1] // 2:
        fails.append(f"{case}: world up at 45 degrees: the beacon in the screen's corner (past the sight square) is not "
                     f"drawn ({green} green px at {corner})")
    p.command("clearwalls 0")
    p.command("plainsight 0")

    # Films: a turn (the host still, the ship turns about the player) and a drift (the ship still, the host moves)
    p.command("lag 160 3")
    fails += run_film(case, p, "world_turn", ["pose 25.3 21.2 10"], "drift 0 0 12", "hostobj", None,
                      turn=("mob", "nose"))
    fails += run_film(case, p, "world_drift", ["pose 25.3 20.2 30"], "drift -0.93 0.37 0", "nose", "hostobj")
    p.command("lag 0 1")
    p.command("stop")

    # Locked by the game: its choices are off (a pick of a disabled entry does nothing); back to ship up
    p.command("camlock 1")
    got = wait_winget(p, "opendream_shuttlecam_ship", "is-disabled")
    if got is not True:
        fails.append(f"{case}: camlock: is-disabled {got}")
    p.command("camlock 0")
    p.command("camera ship")
    if server_camera(p, 0) != 0:
        fails.append(f"{case}: back to ship up: od_shuttle_camera() on the server is not 0")
    p.command("pose 25.3 20.2 30")
    time.sleep(0.4)
    frame, _ = last_frame(p)
    nose = centre(frame, C["nose"])
    mob = centre(frame, C["mob"])
    if nose is None or abs(nose[0] - mob[0]) > 1 or abs(mob[1] - nose[1] - 64) > 1:
        fails.append(f"{case}: back to ship up: nose at {nose}, player at {mob} (want 64 px above)")
    return fails


STAR = (0xFF, 0x20, 0x40)


def stars(case, p):
    """SHUTTLE-11: a screen holder with OD_MAP_TURN (as /tg/'s parallax home), a star 96 px east of the view centre in
    its vis_contents. On board in Ship up it turns about the view centre with the world map (ship at a: the world is
    turned -a on the screen); in World up it does not turn; off the ship it does not turn."""
    fails = []
    p.command("lag 0 1")
    p.command("stop")
    p.command("board")
    p.command("stars 1")
    for mode, a in (("ship", 0), ("ship", 90), ("ship", 180), ("ship", 33), ("world", 33), ("world", 180)):
        p.command(f"camera {mode}")
        p.command(f"pose 25.3 20.2 {a}")
        if mode == "world":
            wait_winget(p, "opendream_shuttlecam_world", "is-checked")
        time.sleep(0.4)  # The placed pose reaches the client; nothing to wait on in the frame
        frame, f = last_frame(p)
        mob, star = centre(frame, C["mob"]), centre(frame, STAR, 30)
        turn = -a if mode == "ship" else 0
        r = rot(turn, (96, 0))
        want = (mob[0] + r[0], mob[1] - r[1]) if mob else None
        print(f"  {case}: stars {mode} up at {a} deg: star at {star}, want {want}")
        if star is None or want is None or math.hypot(star[0] - want[0], star[1] - want[1]) > 3:
            (OUT / f"stars_{mode}_{a}.png").write_bytes(f.read_bytes())
            fails.append(f"{case}: stars ({mode} up, {a} deg): the OD_MAP_TURN star at {star}, want {want}")
    p.command("camera ship")
    p.command("leave")
    p.command("pose 25.3 20.2 90")
    time.sleep(0.4)
    frame, _ = last_frame(p)
    mob, star = centre(frame, C["mob"]), centre(frame, STAR, 30)
    if not mob or not star or math.hypot(star[0] - mob[0] - 96, star[1] - mob[1]) > 3:
        fails.append(f"{case}: stars off the ship (ship at 90): star at {star}, player at {mob}, want 96 px east of it")
    p.command("stars 0")
    p.command("board")
    return fails


def run_shuttlecam(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlefly", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        if os.environ.get("SHUTTLECAM_ONLY") != "stars":
            fails += films(case, p)
            fails += world_up(case, p)
        fails += stars(case, p)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
