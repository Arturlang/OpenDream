"""stepwalk (scenes/stepwalk): a player with /tg/'s keys and move delay on a server with slow ticks and 43 ms of lag. Checks
for double steps.

Loads: a third of the ticks take 130 ms and the others 20 ms, or one tick takes 250 ms every 2 seconds. BYOND starts the
next tick right after a slow one and never catches up on missed ones, so steps are never closer than the move delay.
Each load holds a key for HOLD_MS (checks the time between steps and the drawn speed) and does TAPS short taps, which must
give one step each. Numbers are in out/stepwalk/metrics.txt.
"""
import json
import time
from pathlib import Path

from held import gaps, too_busy

HARNESS = Path(__file__).resolve().parent.parent
OUT = HARNESS / "out" / "stepwalk"
NOTES = HARNESS / "scenes" / "stepwalk" / "events_steps.txt"
LOADS = ((2, "uneven ticks"), (3, "250 ms stalls"))
DELAY_MS = 150
MIN_GAP_MS = 110  # catching up on a missed tick makes it 100 or less
HOLD_MS = 6000
TAPS = 12
TAP_MS = 140   # a longer tap can give two steps
MAX_SPEED = 1.35  # times the walk's speed, measured over 50 ms


def notes(p):
    NOTES.unlink(missing_ok=True)
    p.command("save")
    end = time.time() + 10
    while time.time() < end:
        text = NOTES.read_text("utf-8") if NOTES.exists() else ""
        if text.endswith("\n"):
            return [(what, float(at) * 100) for what, _, at in (ln.split("\t") for ln in text.splitlines() if ln)]
        time.sleep(0.05)
    return []


def top_speed(rows):
    """The highest drawn speed of our mob over 50 ms, relative to the walk's speed"""
    pts = [(r[15], r[5]) for r, after in zip(rows, rows[1:]) if after[2] > r[2] and r[5] is not None]
    top = j = 0
    for i, (t, x) in enumerate(pts):
        while j < len(pts) and pts[j][0] - t < 50:
            j += 1
        if j < len(pts):
            top = max(top, (pts[j][1] - x) / (pts[j][0] - t) * DELAY_MS)
    return top


def held_walk(p):
    """(ms between steps, top drawn speed, delayed client frames), or None if the client released the key on its own"""
    p.command("start")
    time.sleep(0.5)
    p.send("keydown", "D")
    rows = p.send("track", "-", HOLD_MS, "eye")["rows"]
    p.send("keyup", "D")
    time.sleep(0.7)
    got = notes(p)
    down = next((t for what, t in got if what == "down"), 0)
    up = next((t for what, t in got if what == "up"), 0)
    if up - down < HOLD_MS - 500:
        return None
    steps = [t for what, t in got if what == "step"]
    return [b - a for a, b in zip(steps, steps[1:])], top_speed(rows), gaps([r[0] for r in rows])


def tap_walk(p):
    """Number of steps for each tap that was short enough"""
    p.command("start")
    time.sleep(0.5)
    real = []
    for _ in range(TAPS):
        start = time.time()
        p.send("keydown", "D")
        p.send("keyup", "D")
        real.append((time.time() - start) * 1000)
        time.sleep(0.45)
    time.sleep(0.5)
    steps = []
    for what, _ in notes(p):
        if what == "down":
            steps.append(0)
        elif what == "step" and steps:
            steps[-1] += 1
    return [n for n, ms in zip(steps, real) if ms <= TAP_MS] if len(steps) == TAPS else []


def run_stepwalk(case, golden, odh, Probe, ProbeError):
    OUT.mkdir(parents=True, exist_ok=True)
    fails, lines = [], []
    p = Probe("odprobe", timeout=HOLD_MS / 1000 + 10)
    odh("scene", "stepwalk", 700, 400, "--od-only", "--wait", 0, "--cvar", p.cvar, "--cvar", "display.vsync=false",
        "--cvar", "net.fakelagmin=0.0215", "--server-cvar", "net.fakelagmin=0.0215")
    try:
        p.wait_ready()
        for load, name in LOADS:
            p.command(f"setload {load}")
            for _ in range(3):
                walk = held_walk(p)
                if walk and not walk[2]:
                    break
            if not walk or len(walk[0]) < 10:
                fails.append(f"{case}: {name}: no whole walk with the key held")
                continue
            steps, top, held_up = walk
            close = sum(gap < MIN_GAP_MS for gap in steps)
            lines.append(f"{name}: key held: {len(steps) + 1} steps, {min(steps):.0f}-{max(steps):.0f} ms apart, {close} "
                         f"too close, drawn at most at {top:.2f} x the walk{too_busy(held_up)}")
            if close:
                fails.append(f"{case}: {name}: {close} of {len(steps)} steps came {min(steps):.0f} ms or more after the "
                             f"last, the move delay is {DELAY_MS} ms")
            if top > MAX_SPEED and not held_up:
                fails.append(f"{case}: {name}: drawn at {top:.2f} x the walk's speed (most {MAX_SPEED})")
            taps = tap_walk(p)
            lines.append(f"{name}: steps per tap {taps}")
            if len(taps) < TAPS / 3:
                fails.append(f"{case}: {name}: only {len(taps)} taps were short enough to judge")
            if any(n != 1 for n in taps):
                fails.append(f"{case}: {name}: {sum(n != 1 for n in taps)} of {len(taps)} taps didn't give one step: {taps}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    for line in lines:
        print(f"  {case}: {line}")
    (OUT / "metrics.txt").write_text("\n".join(lines) + "\n", "utf-8")
    (OUT / "result.json").write_text(json.dumps(fails), "utf-8")
    return fails
