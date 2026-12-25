"""tgdrift: a /tg/station film of walking off into space and back (PHYS-2), with tground's round start.

    python -I tgdrift.py [--game DIR] [--lag] [--define NAME ...] [--keep]

tgdrift_probe.dm (after the spawn) makes a plating strip with gravity in clear space and a wall 10 tiles past it. Per
film (client.fps 20, 60, 240): walk east along the strip, step off into tg's drift, stop with the wall in reach,
push off it, drift back, land on the strip, walk on. The client's drawn place of the player each frame (probe
"track - MS eye"). Measures as driftfilm (regress/drift_cases.py): largest step back against the way of motion, top
frame speed against the walk's speed, frames standing still in a short run while moving (stop-and-go). The walk on the
strip is the reference: the east part (step-off, drift, stop) and the west part (push-off, drift, landing, walk)
must be as good as it. --lag: server net.fakelagmin 0.05, fakelagrand 0.02. The round's runtimes as tground.
--define OPENDREAM_NO_SPACE_DRIFT: tg's move loop (the "before").
Then the zero-g films (tgdrift_probe.dm run_zerog: along a wall with no gravity, let go, into gravity and back, off
the wall's end, a jetpack) and a hull hold film on the mining shuttle (run_hold). Their "before":
--define OPENDREAM_NO_ZEROG_WALK --define OPENDREAM_NO_HOLD_ON_GRID.
--only-pt3: server checks only, no film (MOVE-67: diagonal gap to a wall, crate push at contact, thin windows, door
offset, ninja dash in space); lines "ODDRIFT pt3 ..." and "ODDRIFT FAIL pt3 ...".
--only-zgwall: server checks only: wall contact with no gravity against the same keys with gravity. --only-lag: a film of
moves in space with every tick held to 167 % (40 % time dilation): no step back. Both
options: both in one round.
--only-close: server checks only: a drift stops right at the wall, and a key pressed there works immediately.
--zgpick-early: the zero-g pick test starts at once after the spawn (tg still holds the mob: the failing-first case
of its wait). --client-cvar NAME=VALUE: a client cvar for a comparison. Each film's fails carry the PC load (other
OpenDream processes, CPU) and how late server states came; still frames that end on a late state are listed
(late_state), not counted.
Needs about 6 GB of free memory: refuses to start below. Numbers: out/tgdrift<slot>/metrics.txt.
Exit 0 pass, 1 fail.
"""
import json, os, re, subprocess, sys, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent))
import tground  # noqa: E402
import odh  # noqa: E402
from probe import Probe, ProbeError  # noqa: E402

OUT = odh.OUT / f"tgdrift{odh.SLOT or ''}"
FILM_MS = 19000
FILM_MS_OF = {"film": FILM_MS, "zgfilm": 28000, "holdfilm": 15000, "tapfilm": 12000, "slidefilm": 34000, "diagfilm": 5500, "gwalkfilm": 46000, "lagfilm": 42000}
MIN_FREE_GB = 6.0
MAX_BACK = 1.0
MAX_SPIKE = 1.6
MAX_EXTRA_STALLS = 2
# Film notes (not limits): a film is on a busy PC when another OpenDream process runs or all cores are busier than
# this (%). Server states reached the client's frames at most this late (p90, ms, against the tick rhythm) in the
# passing runs of 2026-12-12
BUSY_CPU = 30
GOOD_LATE_P90 = 15


def free_gb():
    r = subprocess.run(["powershell", "-NoProfile", "-Command",
                        "(Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory"], capture_output=True, text=True)
    try:
        return int(r.stdout.strip()) / 1024 / 1024
    except ValueError:
        return 0.0


def cpu_times():
    """(idle, total) 100 ns units of all cores (GetSystemTimes)"""
    import ctypes
    idle, kern, user = ctypes.c_ulonglong(), ctypes.c_ulonglong(), ctypes.c_ulonglong()
    if not ctypes.windll.kernel32.GetSystemTimes(ctypes.byref(idle), ctypes.byref(kern), ctypes.byref(user)):
        return 0, 0
    return idle.value, kern.value + user.value  # kernel time includes idle


def other_od():
    """OpenDream processes of other slots or the user (not this run's)"""
    st = odh.load()
    mine = {v for v in st.values() if isinstance(v, int)}
    # A server host's child (the server itself) is this run's too
    mine |= {c for v in list(mine) for c in odh.children(v)}
    r = subprocess.run(["powershell", "-NoProfile", "-Command",
                        "Get-Process OpenDreamServer,OpenDreamClient -ErrorAction SilentlyContinue | ForEach-Object { $_.Id }"],
                       capture_output=True, text=True)
    return len([p for p in r.stdout.split() if p.isdigit() and int(p) not in mine])


def state_lateness(rows):
    """How late server states reached the client's frames (ms against a steady tick rhythm, 0 = the earliest):
    (median, p90, max). It varies from run to run on the same build and a quiet PC (p90 12-45 ms on 2026-12-14)."""
    arr = [(r[10], r[0]) for p, r in zip(rows, rows[1:])
           if len(r) > 10 and r[10] is not None and p[10] is not None and r[10] != p[10]]
    if len(arr) < 10:
        return 0.0, 0.0, 0.0
    period = (arr[-1][1] - arr[0][1]) / max(1, arr[-1][0] - arr[0][0])
    late = [t - k * period for k, t in arr]
    base = min(late)
    late = sorted(x - base for x in late)
    return late[len(late) // 2], late[int(len(late) * 0.9)], late[-1]


def state_arrivals(rows):
    """[(ms, late)]: when each new server state reached the client's frames and how much later than the film's
    median state (ms, against the tick rhythm)"""
    arr = [(r[10], r[0]) for p, r in zip(rows, rows[1:])
           if len(r) > 10 and r[10] is not None and p[10] is not None and r[10] != p[10]]
    if len(arr) < 10:
        return []
    period = (arr[-1][1] - arr[0][1]) / max(1, arr[-1][0] - arr[0][0])
    late = [t - k * period for k, t in arr]
    med = sorted(late)[len(late) // 2]
    return [(t, x - med) for (_k, t), x in zip(arr, late)]


def measure(pts, lo, hi, sign, top, stops=(), arrivals=()):
    """pts [(ms, x)]: back (px, against sign), spike (x top speed), stalls, frames; only frames with lo <= x <= hi.
    Still frames at a place the game stopped the drift (stops) are a stop, not a stall. arrivals (state_arrivals):
    a still run that ends when a late state comes, and is no longer than that state was late plus a frame, waited on
    the server (a handover to a step the server sends): listed as "late_state", not counted. A wait longer than the
    state's lateness (a tick too many, as the old rounding in the step into gravity) still counts."""
    pts = [(t, x) for t, x in pts if lo <= x <= hi]
    gaps = sorted(b[0] - a[0] for a, b in zip(pts, pts[1:]) if b[0] > a[0])
    frame = gaps[len(gaps) // 2] / 1000 if gaps else 0
    back = spike = 0.0
    where = {}
    for (t0, x0), (t1, x1) in zip(pts, pts[1:]):
        dx = (x1 - x0) * sign
        if abs(dx) > 3:  # put back (forceMove)
            continue
        if -dx * 32 > back:
            back, where["back"] = -dx * 32, round(x1, 2)
        dt = max((t1 - t0) / 1000, frame / 2)
        if dt > 0 and abs(dx) / dt / top > spike:
            spike, where["jump"] = abs(dx) / dt / top, round(x1, 2)
    # Stop-and-go: a run of still frames under 100 ms between frames that move the same way
    stalls, i = 0, 1
    while i < len(pts) - 1:
        if abs(pts[i][1] - pts[i - 1][1]) < 1e-4:
            j = i
            while j < len(pts) and abs(pts[j][1] - pts[j - 1][1]) < 1e-4:
                j += 1
            moving_before = i >= 2 and (pts[i - 1][1] - pts[i - 2][1]) * sign > 1e-4
            moving_after = j < len(pts) and (pts[j][1] - pts[j - 1][1]) * sign > 1e-4
            at_stop = any(abs(pts[i][1] - s) < 0.06 for s in stops)
            still_ms = pts[j - 1][0] - pts[i - 1][0]
            if moving_before and moving_after and still_ms < 100 and not at_stop:
                late = max((lt for t, lt in arrivals if pts[i - 1][0] < t <= pts[j][0]), default=None)
                if late is not None and still_ms <= late + frame * 1000:
                    where.setdefault("late_state", []).append((round(pts[i][1], 2), j - i, round(late)))
                else:
                    stalls += j - i
                    where.setdefault("stalls", []).append(round(pts[i][1], 2))
            i = j
        else:
            i += 1
    return back, spike, stalls, where


def frame_clock(rows):
    """The rows with r[0] on the clock each frame was drawn for: game time (r[1]; glides follow it), made monotonic
    (where it goes back, a reset, the probe's step is taken). The probe's own clock (r[0]) is read late in the frame:
    after a frame that took long to render it is off by that time (seen: a 12 ms frame then a 1.5 ms one, measured as
    a 4-6x jump of a walk drawn smoothly). That is the PC's frame pacing, not the drawing. Rows with the frame clock
    (r[15], FrameClockSystem: what the frame is drawn for) take it."""
    if rows and all(len(r) > 15 and r[15] is not None for r in rows):
        return [[r[15]] + list(r[1:]) for r in rows]
    out, t = [], None
    for i, r in enumerate(rows):
        if i == 0 or len(r) < 2 or r[1] is None or rows[i - 1][1] is None:
            t = r[0] if t is None else t + (r[0] - rows[i - 1][0])
        else:
            step = r[1] - rows[i - 1][1]
            t += step if step > 0 else r[0] - rows[i - 1][0]
        out.append([t] + list(r[1:]))
    return out


def when(r):
    return r[0]


def analyse(label, rows, x0, walk_delay, lines, fails, stops=()):
    # Only drawn frames (r[2]: frames drawn; the loop runs at 120 a second under a lower client.fps)
    pts = [(when(r), r[5]) for i, r in enumerate(rows) if len(r) > 6 and i + 1 < len(rows) and rows[i + 1][2] > r[2]]
    if len(pts) < 50:
        fails.append(f"{label}: {len(pts)} frames filmed")
        return
    top = max(10 / walk_delay if walk_delay > 0 else 0, 2.0)
    imax = max(range(len(pts)), key=lambda i: pts[i][1])
    east, west = pts[:imax + 1], pts[imax:]
    floor_end = x0 + 10
    arr = state_arrivals(rows)
    ref = measure(east, x0 + 2.5, floor_end - 0.5, 1, top, (), arr)
    parts = {"plain walk (strip, east)": ref,
             "step off, drift, stop (east)": measure(east, floor_end - 2, 1e9, 1, top, stops, arr),
             "push off, drift, land, walk (west)": measure(west, -1e9, 1e9, -1, top, stops, arr)}
    lines.append(f"{label}: drift stopped by the game at x {[round(s, 2) for s in stops]}")
    with open(OUT / f"path_{label.replace(' ', '_').replace(',', '')}.txt", "w", encoding="utf-8") as f:
        f.write("\n".join(f"{t} {x:.4f}" for t, x in pts))
    for name, (back, spike, stalls, where) in parts.items():
        lines.append(f"{label}: {name}: step back {back:.2f} px, top frame speed {spike:.2f} x, stalls {stalls}; at x {where}")
    rb, rs, rst, _ = ref
    for name, (back, spike, stalls, _w) in list(parts.items())[1:]:
        if back > max(MAX_BACK, rb + 0.5):
            fails.append(f"{label}: {name}: steps back {back:.2f} px (plain walk {rb:.2f})")
        if spike > max(MAX_SPIKE, rs * 1.2):
            fails.append(f"{label}: {name}: a frame at {spike:.2f} x the walk speed (plain walk {rs:.2f})")
        if stalls > rst + MAX_EXTRA_STALLS:
            fails.append(f"{label}: {name}: {stalls} frames stood still while moving (plain walk {rst})")
    return ref


def drawn(rows, col):
    """(ms, value of column col) of the drawn frames (r[2]: frames drawn)"""
    return [(when(r), r[col]) for i, r in enumerate(rows) if len(r) > 12 and i + 1 < len(rows) and rows[i + 1][2] > r[2]]


def judge(label, parts, ref, lines, fails):
    rb, rs, rst = (ref[0], ref[1], ref[2]) if ref else (0.0, 1.0, 0)
    for name, (back, spike, stalls, where) in parts.items():
        lines.append(f"{label}: {name}: step back {back:.2f} px, top frame speed {spike:.2f} x, stalls {stalls}; at x {where}")
        if back > max(MAX_BACK, rb + 0.5):
            fails.append(f"{label}: {name}: steps back {back:.2f} px (plain walk {rb:.2f})")
        if spike > max(MAX_SPIKE, rs * 1.2):
            fails.append(f"{label}: {name}: a frame at {spike:.2f} x the walk speed (plain walk {rs:.2f})")
        if stalls > rst + MAX_EXTRA_STALLS:
            fails.append(f"{label}: {name}: {stalls} frames stood still while moving (plain walk {rst})")


def analyse_zerog(label, rows, walk_delay, lines, fails, stops, ref):
    """Zero-g film: east along the wall (a stop between tiles), into gravity; west back into zero g, along the wall
    and off its end (drift); then the jetpack east. Split at the turning points of x."""
    pts = drawn(rows, 5)
    if len(pts) < 50:
        fails.append(f"{label}: {len(pts)} frames filmed")
        return
    top = max(10 / walk_delay if walk_delay > 0 else 0, 2.0)
    imax = max(range(len(pts)), key=lambda i: pts[i][1])
    imin = imax + min(range(len(pts) - imax), key=lambda i: pts[imax + i][1])
    with open(OUT / f"path_{label.replace(' ', '_').replace(',', '')}.txt", "w", encoding="utf-8") as f:
        f.write("\n".join(f"{t} {x:.4f}" for t, x in pts))
    # Raw rows (game time, last server tick: how far the client draws ahead of the states it has)
    (OUT / f"rows_{label.replace(' ', '_').replace(',', '')}.json").write_text(json.dumps(rows), "utf-8")
    lines.append(f"{label}: stops at x {[round(s, 2) for s in stops]}")
    arr = state_arrivals(rows)
    parts = {"along the wall, let go, into gravity (east)": measure(pts[:imax + 1], -1e9, 1e9, 1, top, stops, arr),
             "out of gravity, along the wall, off its end (west)": measure(pts[imax:imin + 1], -1e9, 1e9, -1, top, stops, arr),
             "jetpack from rest, let go (east)": measure(pts[imin:], -1e9, 1e9, 1, top, stops, arr)}
    judge(label, parts, ref, lines, fails)


def analyse_hold(label, rows, walk_delay, lines, fails):
    """Hold film: on the ship's grid the mob is carried round as the ship drifts and turns, crawls both ways and lets
    go. World place per frame (r[11], r[12]): top frame speed against the median moving speed, still frames."""
    pts = [(when(r), r[11], r[12]) for i, r in enumerate(rows) if len(r) > 12 and i + 1 < len(rows) and rows[i + 1][2] > r[2]]
    if len(pts) < 50:
        fails.append(f"{label}: {len(pts)} frames filmed")
        return
    speeds, still, jump = [], 0, 0.0
    for (t0, x0, y0), (t1, x1, y1) in zip(pts, pts[1:]):
        if t1 <= t0:
            continue
        d = ((x1 - x0) ** 2 + (y1 - y0) ** 2) ** 0.5
        if d > 1.5:  # Put there by the probe (before the hold, after it)
            continue
        speeds.append(d / ((t1 - t0) / 1000))
        jump = max(jump, d * 32)
    moving = sorted(s for s in speeds if s > 0.05)
    med = moving[len(moving) // 2] if moving else 0
    top = max(speeds) if speeds else 0
    # Still frames between moving ones (the ship always moves in this film)
    for a, b, c in zip(speeds, speeds[1:], speeds[2:]):
        if b < 1e-3 and a > 0.05 and c > 0.05:
            still += 1
    walk = 10 / walk_delay if walk_delay > 0 else 2.0
    spike = top / max(med, 0.1)
    lines.append(f"{label}: median speed {med:.2f} t/s, top frame {top:.2f} t/s ({spike:.2f} x median, walk {walk:.2f}), "
                 f"largest frame step {jump:.1f} px, still frames {still}")
    with open(OUT / f"path_{label.replace(' ', '_').replace(',', '')}.txt", "w", encoding="utf-8") as f:
        f.write("\n".join(f"{t} {x:.4f} {y:.4f}" for t, x, y in pts))
    if top > (walk + med) * MAX_SPIKE:
        fails.append(f"{label}: a frame at {top:.2f} t/s (walk {walk:.2f} + carried {med:.2f})")
    if still > MAX_EXTRA_STALLS:
        fails.append(f"{label}: {still} still frames while carried")


def diag_metrics(pts, walk_delay):
    """pts [(ms, x, y)] of drawn frames: per axis the top frame speed against that axis's glide speed, and still
    frames (no motion on an axis that moved the frame before and after). A straight step glides one axis at
    32 / delay px a tick, a diagonal one each axis at 32 / (delay * 1.41, floored to a tick) (tg's move delay)."""
    straight = 10 / walk_delay
    gaps = sorted(b[0] - a[0] for a, b in zip(pts, pts[1:]) if b[0] > a[0])
    frame = gaps[len(gaps) // 2] / 1000 if gaps else 0
    top, where, still, still_at = 0.0, None, 0, []
    for i in range(1, len(pts) - 2):
        p, a, b, c = pts[i - 1], pts[i], pts[i + 1], pts[i + 2]
        if any(abs(q[k] - r[k]) > 1.5 for q, r in ((p, a), (a, b), (b, c)) for k in (1, 2)):
            continue  # put back by the probe
        dt = max((b[0] - a[0]) / 1000, frame / 2)
        for k in (1, 2):
            s = abs(b[k] - a[k]) / dt / straight if dt > 0 else 0
            if s > top:
                top, where = s, (round(b[1], 2), round(b[2], 2), round(b[0]))
            # Still on this axis between frames that move it the same way
            # Moves under 0.1 px (an axis closing a tiny lag in proportion) round to still rows: not counted
            if abs(b[k] - a[k]) < 1e-4 and min(abs(a[k] - p[k]), abs(c[k] - b[k])) > 0.002 and (a[k] - p[k]) * (c[k] - b[k]) > 0:
                still += 1
                still_at.append((round(b[1], 2), round(b[2], 2), round(b[0])))
    return top, where, still, still_at


def analyse_diag(label, rows, walk_delay, lines, fails):
    """Diagonal film (MOVE-27): tg's tile walk with keys switching between straight and diagonal. The own mob's
    drawn place (r[5], r[6]) and the camera (r[3], r[4]) per drawn frame."""
    drawn_rows = [r for i, r in enumerate(rows) if len(r) > 12 and r[5] is not None and i + 1 < len(rows) and rows[i + 1][2] > r[2]]
    if len(drawn_rows) < 50:
        fails.append(f"{label}: {len(drawn_rows)} frames filmed")
        return
    tag = label.replace(" ", "_").replace(",", "")
    (OUT / f"rows_{tag}.json").write_text(json.dumps(rows), "utf-8")
    for name, ix, iy in (("mob", 5, 6), ("camera", 3, 4)):
        pts = [(when(r), r[ix], r[iy]) for r in drawn_rows]
        top, where, still, still_at = diag_metrics(pts, walk_delay)
        lines.append(f"{label}: {name}: top frame speed on an axis {top:.2f} x the straight walk at {where}; still frames "
                     f"{still} at {still_at[:8]}")
        if top > MAX_SPIKE or still > MAX_EXTRA_STALLS:
            fails.append(f"{label}: {name}: a frame at {top:.2f} x the straight walk, {still} still frames")
    times = sorted(b[0] - a[0] for a, b in zip(drawn_rows, drawn_rows[1:]))
    if times:
        lines.append(f"{label}: frame time median {times[len(times) // 2]:.1f} ms, longest {times[-1]:.1f} ms")


GWALK_RX = re.compile(r"ODDRIFT gwalk part=(.+?) keys=(\S+) up=(\d+) start=(\d+),(\d+) path=(.*)$")
# Limit of the gravity pixel walk (MOVE-28): from the tick after the key is up (keyLoop reads the release in it) it
# moves at most GWALK_RUNON tiles with no key (the user: "you being slowly pushed to the center of the tile for no
# reason"). Frame steps are reported, not judged.
GWALK_RUNON = 0.01


def gwalk_parts(text):
    parts = []
    for ln in text.splitlines():
        p = GWALK_RX.search(ln)
        if p:
            path = [tuple(float(v) for v in xy.split(",")) for xy in p[6].split()]
            parts.append((p[1], p[2], int(p[3]), (int(p[4]), int(p[5])), path))
    return parts


def frame_motion(seg):
    """seg [(ms, x, y)]: (median moving step px, worst step px, still frames, backward frames)"""
    steps = [((b[1] - a[1]) * 32, (b[2] - a[2]) * 32) for a, b in zip(seg, seg[1:])]
    lengths = [(dx * dx + dy * dy) ** 0.5 for dx, dy in steps]
    moving = sorted(v for v in lengths if v > 0.064)
    med = moving[len(moving) // 2] if moving else 0
    still = sum(1 for a, b, c in zip(lengths, lengths[1:], lengths[2:]) if a > 0.064 and b <= 0.064 and c > 0.064)
    back = sum(1 for (ax, ay), (bx, by) in zip(steps, steps[1:])
               if (ax * ax + ay * ay) ** 0.5 > 0.064 and (bx * bx + by * by) ** 0.5 > 0.064 and ax * bx + ay * by < 0)
    return med, max(lengths or [0]), still, back


def analyse_gwalk(label, rows, lines, fails, text):
    """Gravity pixel walk film (MOVE-28): per part the server's place each tick (evenness, how far and how long it
    goes on after the key is up, where it rests) and the drawn mob and camera per frame (step evenness, still frames,
    frames that go back)."""
    m = re.search(r"ODDRIFT gwalk area bx=(\d+) by=(\d+) speed=([\d.]+) tick=([\d.]+) pick=(\d)", text)
    parts = gwalk_parts(text)
    if not m or not parts:
        fails.append(f"{label}: no gwalk lines")
        return
    per_tick = float(m[3]) * float(m[4]) / 10
    lines.append(f"{label}: walk {per_tick:.3f} tiles a tick, gravity pick read {m[5]}, parts {len(parts)}")
    for name, keys, up, start, path in parts:
        steps = [((b[0] - a[0]) ** 2 + (b[1] - a[1]) ** 2) ** 0.5 for a, b in zip([start] + path, path)]
        held = [s for s in steps[1:up]]
        last = path[up - 1] if up else start
        after = path[up:]
        moved_after = max([((p[0] - last[0]) ** 2 + (p[1] - last[1]) ** 2) ** 0.5 for p in after] or [0])
        ticks_after = max([i + 1 for i, (a, b) in enumerate(zip([last] + after, after)) if a != b] or [0])
        # From the tick after the key went up: no key, so no motion
        read = after[0] if after else last
        late = max([((p[0] - read[0]) ** 2 + (p[1] - read[1]) ** 2) ** 0.5 for p in after] or [0])
        rest = path[-1]
        off = (round(rest[0] - round(rest[0]), 3), round(rest[1] - round(rest[1]), 3))
        lines.append(f"{label}: {name} [{keys}]: server a tick while held {min(held or [0]):.3f}-{max(held or [0]):.3f}; "
                     f"after the key is up {moved_after:.3f} tiles over {ticks_after} ticks ({late:.3f} after the release "
                     f"tick); rest {rest[0]:.3f},{rest[1]:.3f} (offset {off[0]},{off[1]})")
        if not name.startswith("tile:") and late > GWALK_RUNON:
            fails.append(f"{label}: {name}: moved {late:.3f} tiles over {ticks_after} ticks with no key")
    drawn_rows = [r for i, r in enumerate(rows) if len(r) > 12 and r[5] is not None and i + 1 < len(rows) and rows[i + 1][2] > r[2]]
    tag = label.replace(" ", "_").replace(",", "")
    (OUT / f"rows_{tag}.json").write_text(json.dumps(rows), "utf-8")
    for who, ix, iy in (("mob", 5, 6), ("camera", 3, 4)):
        pts = [(when(r), r[ix], r[iy]) for r in drawn_rows]
        segs = [[]]
        for a, b in zip(pts, pts[1:]):
            if abs(b[1] - a[1]) + abs(b[2] - a[2]) >= 1.5:
                segs.append([])
            segs[-1].append(b)
        if len(segs) < len(parts):
            fails.append(f"{label}: {who}: {len(segs)} parts filmed, {len(parts)} logged")
        for (name, keys, up, start, path), seg in zip(parts, segs):
            med, worst, still, back = frame_motion(seg)
            lines.append(f"{label}: {name}: {who}: step a frame median {med:.2f} px, worst {worst:.2f} px "
                         f"({worst / med if med else 0:.2f} x), still frames {still}, frames going back {back}; rest "
                         f"{seg[-1][1]:.3f},{seg[-1][2]:.3f}")


def analyse_taps(label, rows, lines, fails):
    """Tap film (PHYS-3): taps east, pick off then on (a jump west between). Where the drawn mob rests (still 250 ms
    or more): offset from the tile centre; step back px."""
    pts = drawn(rows, 5)
    if len(pts) < 50:
        fails.append(f"{label}: {len(pts)} frames filmed")
        return
    (OUT / f"path_{label.replace(' ', '_')}.txt").write_text("\n".join(f"{t} {x:.4f}" for t, x in pts), "utf-8")
    parts, cur, back = [[]], None, 0.0
    for (t0, x0), (t1, x1) in zip(pts, pts[1:]):
        if x1 - x0 < -1.5:  # put back by the probe: the pick-on half
            parts.append([])
            cur = None
            continue
        back = max(back, (x0 - x1) * 32)
        if abs(x1 - x0) < 1e-4:
            if cur is None:
                cur = [t0, x0]
            elif t1 - cur[0] >= 250 and (not parts[-1] or parts[-1][-1] != round(cur[1], 3)):
                parts[-1].append(round(cur[1], 3))
        else:
            cur = None
    for name, rests in zip(("pick off", "pick on"), parts):
        offs = [round(r - round(r), 2) for r in rests]
        lines.append(f"{label}: {name}: drawn rests at x {rests}, offsets from tile centres {offs}")
    lines.append(f"{label}: step back {back:.2f} px")
    if back > MAX_BACK:
        fails.append(f"{label}: steps back {back:.2f} px")
    on = parts[1] if len(parts) > 1 else []
    if len(on) < 3 or all(abs(r - round(r)) < 0.02 for r in on[1:]):
        fails.append(f"{label}: pick on: taps rest only on tile centres {on}")


SLIDE_RX = re.compile(r"ODDRIFT slide part=(.+?) keys=(\S+) start=(\d+),(\d+) path=(.*)$")
# Contact place (x) of the parts into a block: the centre of the tile before it
SLIDE_INTO = {"gr into wall": 21, "gr into grille": 21, "gr into thin window": 20, "zg jet into wall": 21,
              "zg jet into grille": 21, "zg drift into wall": 21}


def slide_parts(text):
    """(bx, by, tiles a tick of the walk, parts: name -> (keys, start, [(x, y)] per tick)) from the round log"""
    m = re.search(r"ODDRIFT slide area bx=(\d+) by=(\d+) speed=([\d.]+) tick=([\d.]+)", text)
    if not m:
        return None
    parts = {}
    for ln in text.splitlines():
        p = SLIDE_RX.search(ln)
        if p:
            path = [tuple(float(v) for v in xy.split(",")) for xy in p[5].split()]
            parts[p[1]] = (p[2], (int(p[3]), int(p[4])), path)
    return int(m[1]), int(m[2]), float(m[3]) * float(m[4]) / 10, parts


def judge_slide_server(sp, lines, fails):
    """The server's place each tick: diagonal along a wall against the straight key, the wall's end, an inner
    corner, a gravity walk's start / stop / turn, and moves into blocks"""
    bx, by, per_tick, parts = sp
    lines.append(f"slide: walk {per_tick:.3f} tiles a tick; parts {len(parts)}")
    for mode in ("zg", "gr"):
        s, d = parts.get(f"{mode} straight"), parts.get(f"{mode} diagonal")
        if not s or not d:
            fails.append(f"slide: {mode}: straight or diagonal part missing")
            continue
        sx = [p[0] - s[1][0] for p in s[2][:12]]
        dx = [p[0] - d[1][0] for p in d[2][:12]]
        rise = max(p[1] - d[1][1] for p in d[2])
        steps_s = [b - a for a, b in zip([0] + sx, sx)]
        steps_d = [b - a for a, b in zip([0] + dx, dx)]
        short = max(a - b for a, b in zip(steps_s, steps_d))
        ratio = dx[-1] / sx[-1] if sx[-1] else 0
        lines.append(f"slide: {mode}: 12 key ticks along the wall: straight {sx[-1]:.3f}, diagonal {dx[-1]:.3f} tiles "
                     f"({ratio:.2f} x); diagonal into the wall {rise:.3f}; most a tick behind the straight key {short:.3f}")
        lines.append(f"slide: {mode}: per tick straight {[round(v, 3) for v in steps_s]}")
        lines.append(f"slide: {mode}: per tick diagonal {[round(v, 3) for v in steps_d]}")
        if ratio < 0.97 or short > 0.02:
            fails.append(f"slide: {mode}: diagonal along a wall {ratio:.2f} x the straight key (a tick up to {short:.3f} behind)")
        if rise > 0.01:
            fails.append(f"slide: {mode}: diagonal went {rise:.3f} tiles into the wall above")
        e = parts.get(f"{mode} wall end")
        if e:
            free = bx + 15
            clip = max([p[1] - e[1][1] for p in e[2] if p[0] < free - 0.01] or [0])
            first = next((i for i, p in enumerate(e[2]) if p[0] >= free - 0.01), None)
            up = next((i for i, p in enumerate(e[2]) if p[1] - e[1][1] > 0.05), None)
            lag = up - first if first is not None and up is not None else None
            lines.append(f"slide: {mode}: wall end: past it at tick {first}, up at tick {up}; into the corner {clip:.3f}")
            if clip > 0.01:
                fails.append(f"slide: {mode}: wall end: went {clip:.3f} tiles into the wall's corner")
            if lag is None or lag > 2:
                fails.append(f"slide: {mode}: wall end: the diagonal did not go on at once (tick {first} -> {up})")
        c = parts.get(f"{mode} corner")
        if c:
            xs = [p[0] for p in c[2]]
            turns = sum(1 for a, b, cc in zip(xs, xs[1:], xs[2:]) if (b - a) * (cc - b) < -1e-6)
            rise = max(p[1] - c[1][1] for p in c[2])
            lines.append(f"slide: {mode}: corner: rest x {xs[-1]:.3f} (flush {bx + 2}), into the wall above {rise:.3f}, turns {turns}")
            if abs(xs[-1] - (bx + 2)) > 0.02 or rise > 0.01 or turns:
                fails.append(f"slide: {mode}: inner corner: rest {xs[-1]:.3f} (want {bx + 2}), up {rise:.3f}, back and forth {turns}")
    g = parts.get("gr start stop")
    if g:
        xs = [p[0] - g[1][0] for p in g[2]]
        steps = [b - a for a, b in zip([0] + xs, xs)]
        run_on = xs[-1] - xs[8]
        lines.append(f"slide: gr: start, per tick {[round(v, 3) for v in steps[:4]]} (full {per_tick:.3f}); after the "
                     f"release tick it moved {run_on:.3f} (key 8 ticks, at tick 9 {xs[8]:.3f})")
        if steps[0] < per_tick * 0.9:
            fails.append(f"slide: gr: the first tick moved {steps[0]:.3f}, full speed is {per_tick:.3f}")
        if run_on > 0.01:
            fails.append(f"slide: gr: moved {run_on:.3f} tiles after the tick that read the release")
    t = parts.get("gr turn")
    if t:
        xs = [p[0] for p in t[2]]
        carry = max(xs[7:]) - xs[6]
        lines.append(f"slide: gr: turn east -> south: east {carry:.3f} after the south key was read")
        if carry > 0.01:
            fails.append(f"slide: gr: turn: went on east {carry:.3f} tiles after the turn")
    for name, cx in SLIDE_INTO.items():
        p = parts.get(name)
        if not p:
            fails.append(f"slide: {name}: part missing")
            continue
        xs = [q[0] for q in p[2]]
        top = max(xs)
        back = max([a - b for a, b in zip(xs, xs[1:])] + [0])
        lines.append(f"slide: {name}: server: farthest {top:.3f}, rest {xs[-1]:.3f} (contact {bx + cx}), back {back:.3f}")
        if top > bx + cx + 0.01 or back > 0.001 or abs(xs[-1] - (bx + cx)) > 0.02:
            fails.append(f"slide: {name}: server: farthest {top:.3f}, rest {xs[-1]:.3f}, contact {bx + cx}, back {back:.3f}")


def analyse_slide(label, rows, lines, fails, text):
    """Slide film (PHYS-3): the server's places (log) and the drawn place per frame. The film is split where the
    probe put the mob at a part's start (a jump of 1.5 tiles or more)."""
    sp = slide_parts(text)
    if not sp:
        fails.append(f"{label}: no slide lines")
        return
    judge_slide_server(sp, lines, fails)
    bx, by, per_tick, parts = sp
    pts = [(when(r), r[5], r[6]) for i, r in enumerate(rows) if len(r) > 12 and i + 1 < len(rows) and rows[i + 1][2] > r[2]]
    (OUT / f"path_{label.replace(' ', '_')}.txt").write_text("\n".join(f"{t} {x:.4f} {y:.4f}" for t, x, y in pts), "utf-8")
    segs = [[]]
    for a, b in zip(pts, pts[1:]):
        if abs(b[1] - a[1]) + abs(b[2] - a[2]) >= 1.5:
            segs.append([])
        segs[-1].append(b)
    names = list(parts)
    lines.append(f"{label}: {len(segs)} parts filmed, {len(names)} logged")
    if len(segs) < len(names):
        fails.append(f"{label}: {len(segs)} parts filmed, {len(names)} logged")
    for name, seg in zip(names, segs):
        if len(seg) < 5:
            continue
        keys, start, _path = parts[name]
        xs = [p[1] for p in seg]
        back = 0.0 if "corner" in name else max([(a - b) * 32 for a, b in zip(xs, xs[1:])] + [0])
        rise = max(p[2] - start[1] for p in seg)
        cx = SLIDE_INTO.get(name)
        past = max(xs) - (bx + cx) if cx is not None else 0
        lines.append(f"{label}: {name}: drawn farthest x {max(xs):.3f}, step back {back:.2f} px, up {rise:.3f}" +
                     (f", past the contact {past * 32:.2f} px" if cx is not None else ""))
        if cx is not None and past > 0.01:
            fails.append(f"{label}: {name}: drawn {past * 32:.2f} px into the block")
        if back > MAX_BACK:
            fails.append(f"{label}: {name}: drawn {back:.2f} px back against the key")
        if name in ("zg straight", "gr straight", "zg diagonal", "gr diagonal"):
            # Smooth: frame speed against the walk, still frames between moving ones
            speeds = [(b[1] - a[1]) / ((b[0] - a[0]) / 1000) for a, b in zip(seg, seg[1:]) if b[0] > a[0]]
            walk = per_tick * 20
            top = max(speeds) / walk if speeds and walk else 0
            still = sum(1 for a, b, c in zip(speeds, speeds[1:], speeds[2:]) if abs(b) < 1e-3 and a > 0.05 * walk and c > 0.05 * walk)
            lines.append(f"{label}: {name}: top frame speed {top:.2f} x the walk, still frames {still}")
            if top > MAX_SPIKE or still > MAX_EXTRA_STALLS:
                fails.append(f"{label}: {name}: top frame {top:.2f} x the walk, {still} still frames")
        wall_above = name in ("zg diagonal", "gr diagonal", "zg corner", "gr corner", "zg straight", "gr straight")
        if wall_above and rise > 0.01:
            fails.append(f"{label}: {name}: drawn {rise * 32:.2f} px into the wall above")


ZGWALL_RX = re.compile(r"ODDRIFT zgwall part=(..)[|](.+?) keys=([^ ]+) up=([0-9]+)(?: drifting=([01]))? path=(.*)$")
PX = 1 / 32


def judge_zgwall(text, lines, fails):
    """Wall contact with no gravity against the same keys with gravity: at contact the place across the wall is the
    gravity one within a pixel, and nothing pulls the mob along the wall against its key or in a jump"""
    parts = {}
    for ln in text.splitlines():
        m = ZGWALL_RX.search(ln)
        if m:
            parts[m[1], m[2]] = (m[3], int(m[4]), [tuple(float(v) for v in xy.split(",")) for xy in m[6].split()])
    if len(parts) < 13 * 3 + 4:
        fails.append(f"zgwall: {len(parts)} parts logged")
    speed = re.search(r"ODDRIFT zgwall area .* speed=([0-9.]+) tick=([0-9.]+)", text)
    tick = float(speed[1]) * float(speed[2]) / 10 if speed else 0.34
    for (mode, name), (keys, up, path) in parts.items():
        x0, y0 = path[0]
        x1, y1 = path[-1]
        west = "corner" in name
        back = max([(b[0] - a[0] if west else a[0] - b[0]) for a, b in zip(path, path[1:])] + [0])
        jump = max([abs(b[0] - a[0]) for a, b in zip(path, path[1:])] + [0])
        down = max([a[1] - b[1] for a, b in zip(path, path[1:])] + [0])
        lines.append(f"zgwall: {mode} {name}: from {x0:.3f},{y0:.3f} to {x1:.3f},{y1:.3f}; back along {back:.3f}, down {down:.3f}, "
                     f"largest step along {jump:.3f}")
        if back > PX:
            fails.append(f"zgwall: {mode} {name}: pulled {back * 32:.1f} px back along the wall")
        if down > PX and name != "straight along thin windows":
            fails.append(f"zgwall: {mode} {name}: pulled {down * 32:.1f} px off the wall")
        # A stop that happens to end on a tile centre looks the same as being centred there
        if mode != "gr" and name.endswith("then into wall") and abs(x1 - round(x1)) < 0.002:
            fails.append(f"zgwall: {mode} {name}: rests on the tile's centre {x1:.3f}")
        if jump > max(tick, 5 / 20 if "drift" in name else 0) * 1.1 + 0.01:
            fails.append(f"zgwall: {mode} {name}: a step of {jump:.3f} along the wall in a tick (a tick is {tick:.3f})")
        ref = parts.get(("gr", name))
        if mode == "gr" or not ref:
            continue
        gx, gy = ref[2][-1]
        into = keys.endswith("x12") and keys.startswith("1x")
        areas = [m for m in re.findall(r"ODDRIFT zgwall area mode=(..) bx=([0-9]+) by=([0-9]+)", text)]
        base = {m: (int(bx), int(by)) for m, bx, by in areas}
        dx = (x1 - base[mode][0]) - (gx - base["gr"][0])
        dy = (y1 - base[mode][1]) - (gy - base["gr"][1])
        lines.append(f"zgwall: {mode} {name}: against gravity x {dx * 32:+.1f} px, y {dy * 32:+.1f} px")
        # Straight into a block: the same place. Else only the place across the wall (the ease moves it less along it)
        if into and abs(dx) > PX or "end" not in name and "corner" not in name and abs(dy) > PX:
            fails.append(f"zgwall: {mode} {name}: rests {dx * 32:+.1f},{dy * 32:+.1f} px from the gravity walk's place")


def judge_zgclose(text, lines, fails):
    """The gap between a drift and its wall, and the ticks until the mob moves after a key press, compared with a press at
    rest. Rule 0 has the closing turned off and is only listed."""
    points = lambda s: [tuple(float(v) for v in xy.split(",")) for xy in s.split()]
    m = re.search(r"ODDRIFT zgclose area wall=([0-9]+)", text)
    drifts = re.findall(r"ODDRIFT zgclose drift rule=([01]) part=(.+?) handler=([01]) path=(.*)", text)
    keys = re.findall(r"ODDRIFT zgclose key rule=([01]) pick=([01]) key=([0-9]+) from=([a-z]+) path=(.*)", text)
    if not m or len(drifts) != 12 or len(keys) != 36:
        fails.append(f"zgclose: {len(drifts)} drifts and {len(keys)} keys logged")
        return
    contact = int(m[1]) - 1
    for rule, name, handler, path in drifts:
        pts = points(path)
        x, y = pts[-1]
        gap = (contact - y) * 32
        side = max(abs(b[0] - a[0]) for a, b in zip(pts, pts[1:]))
        lines.append(f"zgclose: rule {rule}: {name}: gap to the wall {gap:.1f} px, rests at {x:.3f},{y:.3f}, largest step along it {side:.3f}")
        if rule == "1" and (abs(gap) > 0.1 or handler == "1"):
            fails.append(f"zgclose: {name}: {gap:.1f} px from the wall, still drifting {handler}")
        if rule == "1" and "angle" not in name and side > 0.001:
            fails.append(f"zgclose: {name}: moved {side:.3f} along the wall")
    for rule, density in re.findall(r"ODDRIFT zgclose door rule=([01]) density=([01]*)", text):
        if density != "1":
            fails.append(f"zgclose: rule {rule}: the drift opened the airlock")
    waits = {}
    for rule, pick, key, src, path in keys:
        pts, d = points(path), int(key)
        want = ((d & 4) // 4 - (d & 8) // 8, (d & 1) - (d & 2) // 2)
        along = [p[0] * want[0] + p[1] * want[1] for p in pts]
        waits[rule, pick, key, src] = next((i for i, v in enumerate(along) if i and v > along[i - 1] + 0.001), 99)
        off = max(a - b for a, b in zip(along, along[1:])) if len(along) > 1 else 0
        lines.append(f"zgclose: rule {rule}: pick {pick}, key {key} from {src}: moves in sample {waits[rule, pick, key, src]}, "
                     f"most against the key {off:.3f}, path {path}")
        if rule == "1" and src == "touch" and off > 0.001:
            fails.append(f"zgclose: pick {pick}, key {key} at the wall: went {off:.3f} against the key")
        if rule == "1" and pick == "1" and key == "2" and abs(pts[-1][0] - pts[0][0]) > 0.001:
            fails.append(f"zgclose: key {key} from {src}: moved {pts[-1][0] - pts[0][0]:.3f} along the wall")
    for (rule, pick, key, src), n in waits.items():
        if rule == "1" and n > waits[rule, pick, key, "rest"]:
            fails.append(f"zgclose: pick {pick}, key {key} from {src}: {n - waits[rule, pick, key, 'rest']} ticks later than from a rest")


def analyse_lag(label, rows, lines, fails):
    """Space moves on a slow server: always east, so no drawn frame may step back (mob, then camera)"""
    (OUT / f"rows_{label.replace(' ', '_').replace(',', '')}.json").write_text(json.dumps(rows), "utf-8")
    for who, ix in (("mob", 5), ("camera", 3)):
        pts = [(when(r), r[ix]) for i, r in enumerate(rows) if len(r) > 12 and r[ix] is not None and i + 1 < len(rows) and rows[i + 1][2] > r[2]]
        worst = pulled = 0.0
        count, at, top = 0, None, None
        for (t0, a), (t1, b) in zip(pts, pts[1:]):
            if top is None or abs(b - a) > 1.2:  # put back by the probe
                top = b
                continue
            top = max(top, b)
            pulled = max(pulled, (top - b) * 32)
            step = (a - b) * 32
            count += step > 0.5
            if step > worst:
                worst, at = step, (round(b, 2), round(t1))
        lines.append(f"{label}: {who}: largest step back {worst:.2f} px in a frame, {pulled:.2f} px in all, {count} steps back, worst at {at}, {len(pts)} frames")
        if worst > 0.5:
            fails.append(f"{label}: {who}: drawn {worst:.2f} px back in a frame ({pulled:.2f} px in all)")


CAP = None  # runcap, set when run as a script
RUN_S = 900.0  # a whole run (compile cached) when none was measured yet
END_S = 90.0  # stop, round logs, analysis


def main(a):
    t_run = time.time()
    game = Path(tground.opt(a, "--game", r"E:\GithubRepos\_agent-copies\tg-shuttles")).resolve()
    if any(game == f.resolve() for f in tground.FORBIDDEN):
        raise SystemExit(f"{game} is the user's own checkout: use a copy")
    OUT.mkdir(parents=True, exist_ok=True)
    # The films are one go of the round's probe: a run cannot be cut into parts. --budget MIN only refuses a run
    # that would not fit (by the last run's time); the cap ends the watch early, with the films got so far.
    run_state = OUT / "run_state.json"
    rs = odh.read_state(run_state)
    need_s = rs.get("total_s", RUN_S)
    left = CAP.remaining() if CAP else 1e9
    budget = tground.opt(a, "--budget")
    room = min(float(budget) * 60, left) if budget else left
    if need_s > room:
        raise SystemExit(f"tgdrift: needs about {need_s / 60:.1f} min (last run), only {room / 60:.1f} min "
                         f"{'in the budget' if budget else 'left on the cap'}: not started")
    gb = free_gb()
    min_free = float(tground.opt(a, "--min-free", MIN_FREE_GB))
    if gb < min_free:
        raise SystemExit(f"tgdrift: {gb:.1f} GB free, under {min_free} GB: /tg/ not started")
    tground.WORK = tground.OUT / f"drift_world_{game.name}"
    tground.make_work(game, extra=("tgdrift_probe.dm",))
    work, dme = tground.WORK, tground.DME
    # --only-zg N: only the zero-g films, N rounds of them in one /tg/ round (one init for many measurements)
    only = work / "tgdrift_only.txt"
    if "--only-zg" in a:
        only.write_text(f"zg {tground.opt(a, '--only-zg', '1')}" + (" early" if "--zgpick-early" in a else ""), "utf-8")
    elif "--only-diag" in a:
        only.write_text("diag", "utf-8")
    elif "--only-diagonal" in a:
        only.write_text("diagonal", "utf-8")
    elif "--only-gwalk" in a:
        only.write_text("gwalk", "utf-8")
    elif "--only-slide" in a:
        only.write_text("slide", "utf-8")
    elif "--only-pt3dash" in a:
        only.write_text("pt3dash", "utf-8")
    elif "--only-zgwall" in a:
        only.write_text("wall lag" if "--only-lag" in a else "zgwall", "utf-8")
    elif "--only-close" in a:
        only.write_text("close", "utf-8")
    elif "--only-lag" in a:
        only.write_text("lag", "utf-8")
    elif "--only-pt3" in a:
        only.write_text("pt3", "utf-8")
    elif only.exists():
        only.unlink()
    defines = ["CBT"] + [a[i + 1] for i, x in enumerate(a) if x == "--define"]
    fresh, why, record = odh.od_fresh(work / dme, defines)
    if not fresh:
        print(f"compiling {dme} ({why})...", flush=True)
        t0 = time.time()
        if odh.cmd_compile_od([str(work), dme, *sum((["-D", d] for d in defines), [])]) or not (work / dme).with_suffix(".json").exists():
            raise SystemExit("tgdrift: FAIL OD compile failed")
        record()
        print(f"compiled in {time.time() - t0:.0f}s", flush=True)

    lag = "--lag" in a
    film_cpu, others_start = {}, 0
    odh.cmd_stop(["od"])
    t_start = time.time()
    log = odh.OUT / "od_server.log"
    fails, lines = [], []
    p = Probe("odprobe", timeout=FILM_MS / 1000 + 20)
    # The engine logs the drift step's time (DRIFTTIME) each 100 ticks: the cost with many items
    server = [str(work), "--json", (work / dme).with_suffix(".json").name, "--wait", "-> Ready",
              "--env", "OPENDREAM_GRID_TIMING=1"]
    if lag:
        server += ["--cvar", "net.fakelagmin=0.05", "--cvar", "net.fakelagrand=0.02"]
    # The zero-g pick at its default (off) whatever the user's saved config has; the probe turns it on for the films
    client = [str(work), "--no-wait", "--cvar", p.cvar, "--cvar", "display.vsync=false", "--cvar", "opendream.zerog_walk=false"]
    # --debug: each drift body's place and stop point per tick (server log DRIFTDBG) and each state the client draws
    # (client log "state ...")
    # --client-cvar NAME=VALUE (repeatable): switch client paths off for a comparison
    for i, x in enumerate(a):
        if x == "--client-cvar":
            client += ["--cvar", a[i + 1]]
    if "--debug" in a:
        server += ["--env", "OPENDREAM_DRIFT_DEBUG=1"]
        client += ["--cvar", "opendream.drift_debug=true"]
    try:
        odh.cmd_od_server(server)
        odh.cmd_od_client(client)
        seen, x0, films_got, clicked = 0, None, [], 0
        others_start = other_od()
        film_rx = re.compile(r"ODDRIFT (film|zgfilm|holdfilm|tapfilm|slidefilm|diagfilm|gwalkfilm|lagfilm) fps=(\d+) walk_delay=([\d.]+)")
        watch_s = min(1500, (CAP.remaining() - END_S) if CAP else 1500)
        while time.time() - t_start < watch_s:
            text = log.read_text("utf-8", "replace") if log.exists() else ""
            m = re.search(r"ODDRIFT area x0=(\d+)", text)
            if m:
                x0 = int(m[1])
            # --only-pt3: a right click through the real client at the map pixel the probe asks for
            clicks = re.findall(r"ODDRIFT pt3 click at=([\d.]+),([\d.]+) n=(\d+)", text)
            if len(clicks) > clicked:
                cx, cy, _n = clicks[clicked]
                clicked += 1
                try:
                    picked = p.send("pick", cx, cy)
                    p.send("mouse", cx, cy, "right")
                    lines.append(f"pt3 click {clicked} at {cx},{cy}: picked {str(picked)[:300]}")
                except ProbeError as e:
                    fails.append(f"pt3 click: probe: {e}")
                (work / "pt3_click_done.txt").write_text("1", "utf-8")
                continue
            films = film_rx.findall(text)
            if len(films) > seen:
                kind, fps, delay = films[seen]
                seen += 1
                label = {"film": "", "zgfilm": "zero-g ", "holdfilm": "hold ", "tapfilm": "taps ", "slidefilm": "slide ", "diagfilm": "diag ", "gwalkfilm": "gwalk ", "lagfilm": "lag "}[kind] + f"{fps} fps" + (", lag 50+-20 ms" if lag else "")
                # Films repeated in one round (--only-zg N): each its own label and files
                repeat = sum(1 for f in films_got if f[3] == kind and f[4] == fps)
                if repeat:
                    label += f" #{repeat + 1}"
                try:
                    p.timeout = FILM_MS_OF[kind] / 1000 + 20
                    c0 = cpu_times()
                    films_got.append((label, frame_clock(p.send("track", "-", FILM_MS_OF[kind], "eye")["rows"]), float(delay), kind, fps))
                    c1 = cpu_times()
                    film_cpu[label] = 100 * (1 - (c1[0] - c0[0]) / max(1, c1[1] - c0[1]))
                except ProbeError as e:
                    fails.append(f"{label}: probe: {e}")
                continue
            # A failed check goes on to the other films; a setup failure (FAIL no ...) ends
            if re.search(r"ODDRIFT (DONE|FAIL no )", text) or "ODROUND FAIL" in text or "ODROUND DONE" in text:
                break
            if not odh.alive(odh.load().get("od_server")):
                fails.append("server exited")
                break
            time.sleep(0.2)
        else:
            fails.append("no ODDRIFT DONE in time")
    finally:
        if "--keep" not in a:
            odh.cmd_stop(["od"])

    text = log.read_text("utf-8", "replace") if log.exists() else ""
    # The places the game stopped the drift (a wall in reach, gravity): a rest there is a stop, not a stall
    stops, film_n = {}, -1
    for ln in text.splitlines():
        if re.search(r"ODDRIFT (film|zgfilm|holdfilm|tapfilm|slidefilm|diagfilm|gwalkfilm|lagfilm) ", ln):
            film_n += 1
        m = re.search(r"ODDRIFT (?:stopped|landed|zstop) x=(\d+) info=\[([^\]]*)\]", ln)
        if m and film_n >= 0:
            info = [float(v) for v in m[2].split(",")] if m[2] else []
            stops.setdefault(film_n, []).append(int(m[1]) + (info[2] if len(info) > 2 else 0))
    if "--only-zgwall" in a:
        judge_zgwall(text, lines, fails)
    if "--only-close" in a:
        judge_zgclose(text, lines, fails)
    # PC load per film: the checks stay as strict; a fail says when its film ran on a busy PC
    others_end = other_od()
    lines.append(f"load: {gb:.1f} GB free at start, other OpenDream processes {others_start} at start, {others_end} at end")
    notes = {}
    for label, rows, _d, _k, _f in films_got:
        med, p90, mx = state_lateness(rows)
        cpu = film_cpu.get(label, 0)
        others = max(others_start, others_end)
        busy = others > 0 or cpu > BUSY_CPU
        notes[label] = (f" [{'BUSY PC' if busy else 'quiet PC'}: other OD processes {others}, CPU {cpu:.0f}% (busy: any other "
                        f"OD process or over {BUSY_CPU}%); states late median {med:.0f} / p90 {p90:.0f} / max {mx:.0f} ms "
                        f"(p90 {GOOD_LATE_P90} or less in the passing runs of 2026-12-12)"
                        + ("; run again on a quiet PC]" if busy else "]"))
        lines.append(f"{label}: load{notes[label]}")
    refs = {}

    def noted(label, fn, *args):
        n = len(fails)
        r = fn(label, *args)
        fails[n:] = [f + notes.get(label, "") for f in fails[n:]]
        return r

    for k, (label, rows, delay, kind, fps) in enumerate(films_got):
        if kind == "film":
            refs[fps] = noted(label, analyse, rows, x0, delay, lines, fails, stops.get(k, []))
    for k, (label, rows, delay, kind, fps) in enumerate(films_got):
        if kind == "zgfilm":
            noted(label, analyse_zerog, rows, delay, lines, fails, stops.get(k, []), refs.get(fps))
        elif kind == "holdfilm":
            noted(label, analyse_hold, rows, delay, lines, fails)
        elif kind == "tapfilm":
            noted(label, analyse_taps, rows, lines, fails)
        elif kind == "slidefilm":
            noted(label, analyse_slide, rows, lines, fails, text)
        elif kind == "diagfilm":
            noted(label, analyse_diag, rows, delay, lines, fails)
        elif kind == "lagfilm":
            noted(label, analyse_lag, rows, lines, fails)
        elif kind == "gwalkfilm":
            noted(label, analyse_gwalk, rows, lines, fails, text)
    for ln in text.splitlines():
        if "ODDRIFT" in ln or "ODROUND" in ln or "DRIFTTIME" in ln:
            lines.append(ln.split("world.log: ", 1)[-1])
            if "ODDRIFT FAIL" in ln or "ODROUND FAIL" in ln:
                fails.append(ln.split("world.log: ", 1)[-1])
    counts = {}
    for path in tground.round_logs(game, t_start):
        for ln in path.read_text("utf-8", "replace").splitlines():
            rm = tground.RUNTIME_RX.search(ln)
            if rm:
                k = tground.cause_key(rm[1])
                counts[k] = counts.get(k, 0) + 1
    for k, n in sorted(counts.items(), key=lambda x: -x[1]):
        lines.append(f"runtime {n:4}  {k[:200]}")
    lines.append(f"runtimes {sum(counts.values())} ({len(counts)} causes)")
    for ln in lines:
        print("  " + ln)
    (OUT / ("metrics_lag.txt" if lag else "metrics.txt")).write_text("\n".join(lines) + "\n", "utf-8")
    if "no ODDRIFT DONE in time" not in fails and "--only-diag" not in a and "--only-slide" not in a and "--only-diagonal" not in a and "--only-gwalk" not in a and "--only-pt3" not in a and "--only-pt3dash" not in a and "--only-zgwall" not in a and "--only-lag" not in a and "--only-close" not in a:
        odh.write_state(run_state, {**rs, "total_s": round(time.time() - t_run, 1)})
    if fails:
        for f in fails:
            print(f"  ! {f}")
        print("tgdrift: FAIL")
        return 1
    print("tgdrift: OK")
    return 0


if __name__ == "__main__":
    import runcap
    CAP = runcap.start("tgdrift")
    sys.exit(main(sys.argv[1:]))
