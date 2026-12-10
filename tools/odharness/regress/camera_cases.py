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


def run_shuttlecam(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlefly", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        fails += films(case, p)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
