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
MIN_FREE_GB = 6.0
MAX_BACK = 1.0
MAX_SPIKE = 1.6
MAX_EXTRA_STALLS = 2


def free_gb():
    r = subprocess.run(["powershell", "-NoProfile", "-Command",
                        "(Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory"], capture_output=True, text=True)
    try:
        return int(r.stdout.strip()) / 1024 / 1024
    except ValueError:
        return 0.0


def measure(pts, lo, hi, sign, top, stops=()):
    """pts [(ms, x)]: back (px, against sign), spike (x top speed), stalls, frames; only frames with lo <= x <= hi.
    Still frames at a place the game stopped the drift (stops) are a stop, not a stall."""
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
            if moving_before and moving_after and pts[j - 1][0] - pts[i - 1][0] < 100 and not at_stop:
                stalls += j - i
                where.setdefault("stalls", []).append(round(pts[i][1], 2))
            i = j
        else:
            i += 1
    return back, spike, stalls, where


def analyse(label, rows, x0, walk_delay, lines, fails, stops=()):
    # Only drawn frames (r[2]: frames drawn; the loop runs at 120 a second under a lower client.fps)
    pts = [(r[0], r[5]) for i, r in enumerate(rows) if len(r) > 6 and i + 1 < len(rows) and rows[i + 1][2] > r[2]]
    if len(pts) < 50:
        fails.append(f"{label}: {len(pts)} frames filmed")
        return
    top = max(10 / walk_delay if walk_delay > 0 else 0, 2.0)
    imax = max(range(len(pts)), key=lambda i: pts[i][1])
    east, west = pts[:imax + 1], pts[imax:]
    floor_end = x0 + 10
    ref = measure(east, x0 + 2.5, floor_end - 0.5, 1, top)
    parts = {"plain walk (strip, east)": ref,
             "step off, drift, stop (east)": measure(east, floor_end - 2, 1e9, 1, top, stops),
             "push off, drift, land, walk (west)": measure(west, -1e9, 1e9, -1, top, stops)}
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


def main(a):
    game = Path(tground.opt(a, "--game", r"E:\GithubRepos\_agent-copies\tg-shuttles")).resolve()
    if any(game == f.resolve() for f in tground.FORBIDDEN):
        raise SystemExit(f"{game} is the user's own checkout: use a copy")
    gb = free_gb()
    if gb < MIN_FREE_GB:
        raise SystemExit(f"tgdrift: {gb:.1f} GB free, under {MIN_FREE_GB} GB: /tg/ not started")
    OUT.mkdir(parents=True, exist_ok=True)
    tground.WORK = tground.OUT / f"drift_world_{game.name}"
    tground.make_work(game, extra=("tgdrift_probe.dm",))
    work, dme = tground.WORK, tground.DME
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
    try:
        odh.cmd_od_server(server)
        odh.cmd_od_client([str(work), "--no-wait", "--cvar", p.cvar, "--cvar", "display.vsync=false"])
        seen, x0, films_got = 0, None, []
        film_rx = re.compile(r"ODDRIFT film fps=(\d+) walk_delay=([\d.]+)")
        while time.time() - t_start < 1500:
            text = log.read_text("utf-8", "replace") if log.exists() else ""
            m = re.search(r"ODDRIFT area x0=(\d+)", text)
            if m:
                x0 = int(m[1])
            films = film_rx.findall(text)
            if len(films) > seen:
                fps, delay = films[seen]
                seen += 1
                label = f"{fps} fps" + (", lag 50+-20 ms" if lag else "")
                try:
                    films_got.append((label, p.send("track", "-", FILM_MS, "eye")["rows"], float(delay)))
                except ProbeError as e:
                    fails.append(f"{label}: probe: {e}")
                continue
            if re.search(r"ODDRIFT (DONE|FAIL.*)", text) or "ODROUND FAIL" in text or "ODROUND DONE" in text:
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
        if "ODDRIFT film " in ln:
            film_n += 1
        m = re.search(r"ODDRIFT (?:stopped|landed) x=(\d+) info=\[([^\]]*)\]", ln)
        if m and film_n >= 0:
            info = [float(v) for v in m[2].split(",")]
            stops.setdefault(film_n, []).append(int(m[1]) + (info[2] if len(info) > 2 else 0))
    for k, (label, rows, delay) in enumerate(films_got):
        analyse(label, rows, x0, delay, lines, fails, stops.get(k, []))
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
    if fails:
        for f in fails:
            print(f"  ! {f}")
        print("tgdrift: FAIL")
        return 1
    print("tgdrift: OK")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
