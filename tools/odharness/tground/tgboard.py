"""tgboard: boarding a flying /tg/ shuttle with a real client at odd angles (SHUTTLE-12, SHUTTLE-23), tground's round.

    python -I tgboard.py [--game DIR] [--angles 150,180] [--motions still,drift,turn] [--modes ship,world]
                         [--cases in_held,...] [--no-dock] [--keep] [--attach] [--dump CASE:ANGLE:MOTION:MODE ...]
                         [--define NAME ...] [--tag NAME] [--budget MIN] [--resume] [--repeat N]

--budget MIN: the most useful cases that fit (README "Time"); --resume: only cases not done by the last parts.
Exit 3: a part with cases left (run again with --resume).

tgboard_probe.dm flies the mining shuttle (collide off) over clear space with its airlock open; this script drives
it through odb_cmd.txt and plays the player with the real client: keys by probe keydown / keyup (as the OS sends
them, so tg's keyLoop gets them as from a player), the hull hold by a probe mouse click on the hull. Per case:
the server's trace per tick (where the player is, its level, facing in the world, the key, hold, drift) and the
client's film (probe track eye at the client's frames). Cases:
  in_held   from space beside the airlock, the key into it held (the straight key nearest the way in, lined up)
  out_held  from 2 tiles in, the ship key out held (keys on board are the ship's frame in both camera modes)
  in_diag   as in_held with the diagonal key nearest the way in
  out_diag  from inside, the diagonal ship key through the door
  in_letgo  the key in, let go for 0.3 s as the picture turns, the same key again
  in_drop   lined up with two keys, the one along the hull let go on board
  in_tap    taps: the first boards; then taps of the key that is "in" on the screen (Ship up: the ship's frame;
            World up: the world's frame, which the server reads in the ship's frame: the rule, recorded only)
  float_in  3 tiles out, floating at the door at 1.5 t/s (its motion led), the key in held
  step_off  on the door tile: the key out held 0.2 s, then the key back in (world frame) held
  hold      click the hull beside the door's side, crawl past the corner and along the next side, move away
  hold_board click the hull beside the door, crawl to it, board
  dock      (per camera mode) back at its dock holding the hull, dock: put on the station
Checks: the server trace (end place, level changes: no throw-back or bounce, facing flips in the world while the key
stays, stuck in the door) and the film as tgdrift (step back over 1 px, a frame over 1.6x the walk speed, still
frames while moving; the camera's up and turn: no jump over the crossing ease's rate). --attach: a kept round
(--keep) is used again (no restart: probe-only changes). Results: out/tgboard<slot>/results.json, table.txt.
Exit 0 pass, 1 fail.
"""
import json, math, re, sys, threading, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent))
import tground  # noqa: E402
import odh  # noqa: E402
import tgdrift  # noqa: E402
from probe import Probe, ProbeError  # noqa: E402

OUT = odh.OUT / f"tgboard{odh.SLOT or ''}"
ANGLES = [150, 168, 180, 198, 210, 33]
MOTIONS = ["still", "drift", "turn"]
MODES = {"ship": 0, "world": 1}
CASES = ["in_held", "in_letgo", "in_drop", "out_held", "in_diag", "out_diag", "in_tap", "float_in", "step_off", "hold", "hold_board"]
FILM_S = {"in_held": 1.8, "in_letgo": 2.2, "in_drop": 1.8, "out_held": 1.8, "in_diag": 1.6, "out_diag": 1.6, "in_tap": 2.4, "float_in": 3.4,
          "step_off": 1.8, "hold": 3.6, "hold_board": 2.6}
KEYS = {1: "W", 2: "S", 4: "D", 8: "A"}
MIN_FREE_GB = 5.0
MAX_BACK, MAX_SPIKE, MAX_STALLS = 1.0, 1.6, 2
DIRS = {1: 90, 2: 270, 4: 0, 8: 180, 5: 45, 9: 135, 6: 315, 10: 225}
KEY_LEAD = 0.3


class Log:
    def __init__(self, path):
        self.path = path
        self.pos = path.stat().st_size if path.exists() else 0
        self.lines = []

    def poll(self):
        if not self.path.exists():
            return
        with open(self.path, "rb") as f:
            f.seek(self.pos)
            data = f.read()
        cut = data.rfind(b"\n")
        if cut < 0:
            return
        self.pos += cut + 1
        for ln in data[:cut].decode("utf-8", "replace").splitlines():
            if "ODB " in ln:
                self.lines.append(ln.split("ODB ", 1)[1])
            elif "ODROUND FAIL " in ln:  # no round: the wait for "ready" ends now, not after 25 min
                self.lines.append("FAIL round: " + ln.split("ODROUND FAIL ", 1)[1])

    def wait(self, rx, timeout, alive=None):
        deadline = time.time() + timeout
        seen = 0
        while time.time() < deadline:
            self.poll()
            for i in range(seen, len(self.lines)):
                m = re.match(rx, self.lines[i])
                if m:
                    return m
            seen = len(self.lines)
            if alive and not alive():
                raise RuntimeError("server exited")
            time.sleep(0.05)
        raise TimeoutError(f"no ODB line {rx!r} in {timeout}s")


class Driver:
    def __init__(self, work, log, p):
        self.cmd = work / "odb_cmd.txt"
        self.log = log
        self.p = p
        self.n = int(time.time()) % 100000 * 100

    def send(self, *args):
        self.n += 1
        tmp = self.cmd.with_suffix(".tmp")
        tmp.write_text(f"{self.n} " + " ".join(map(str, args)) + "\n", "utf-8")
        # The server may be reading the file this moment (Windows refuses the replace then)
        for attempt in range(50):
            try:
                tmp.replace(self.cmd)
                break
            except PermissionError:
                if attempt == 49:
                    raise
                time.sleep(0.02)
        return str(self.n)

    def down(self, d):
        for bit, key in KEYS.items():
            if d & bit:
                self.p.send("keydown", key)

    def up(self, d):
        for bit, key in KEYS.items():
            if d & bit:
                self.p.send("keyup", key)

    def hold(self, d, secs):
        self.down(d)
        time.sleep(secs)
        self.up(d)


def kv(line):
    return dict(m.groups() for m in re.finditer(r"(\w+)=(\S+)", line))


def wrap(a):
    return (a + 180) % 360 - 180


def film_check(rows, case, walk, lines, fails, label):
    """The client's frames: speed against the walk, steps back, still frames, camera jumps"""
    pts = []
    for i, r in enumerate(rows):
        if len(r) > 14 and r[11] is not None and r[5] is not None and i + 1 < len(rows) and rows[i + 1][2] > r[2]:
            host = abs(r[5] - r[11]) < 1e-3 and abs(r[6] - r[12]) < 1e-3
            pts.append((r[0], r[5], r[6], r[11], r[12], r[13] or 0.0, r[14] or 0.0, host))
    if pts:
        pts = [q for q in pts if q[0] >= pts[0][0] + (KEY_LEAD - 0.1) * 1000]
    if len(pts) < 20:
        fails.append(f"{label}: {len(pts)} frames filmed")
        return {}
    gaps = sorted(b[0] - a[0] for a, b in zip(pts, pts[1:]) if b[0] > a[0])
    frame = gaps[len(gaps) // 2] / 1000 if gaps else 1 / 60
    spike = back = 0.0
    cam = 0.0
    where = {}
    # Main way of each run on one level (its whole move): steps back are against it
    runs, cur = [], [pts[0]]
    for a, b in zip(pts, pts[1:]):
        if b[7] != a[7]:
            runs.append(cur)
            cur = []
        cur.append(b)
    runs.append(cur)
    check_back = case in ("in_held", "out_held", "in_diag", "out_diag", "float_in", "hold_board")
    stalls = 0
    for run in runs:
        dx, dy = run[-1][1] - run[0][1], run[-1][2] - run[0][2]
        L = math.hypot(dx, dy)
        ux, uy = (dx / L, dy / L) if L > 0.5 else (0, 0)
        for a, b in zip(run, run[1:]):
            dt = max((b[0] - a[0]) / 1000, frame / 2)
            mx, my = b[1] - a[1], b[2] - a[2]
            d = math.hypot(mx, my)
            if d > 1.5:  # put there (forceMove)
                continue
            if d / dt / walk > spike:
                spike, where["spike"] = d / dt / walk, round(b[0])
            if check_back and L > 0.5 and -(mx * ux + my * uy) * 32 > back:
                back, where["back"] = -(mx * ux + my * uy) * 32, round(b[0])
        if L > 0.5:
            proj = [p[1] * ux + p[2] * uy for p in run]
            i = 1
            while i < len(proj) - 1:
                if abs(proj[i] - proj[i - 1]) < 1e-4:
                    j = i
                    while j < len(proj) and abs(proj[j] - proj[j - 1]) < 1e-4:
                        j += 1
                    before = i >= 2 and proj[i - 1] - proj[i - 2] > 1e-4
                    after = j < len(proj) and proj[j] - proj[j - 1] > 1e-4
                    if before and after and run[j - 1][0] - run[i - 1][0] < 100:
                        stalls += j - i
                        where.setdefault("stall", []).append(round(run[i][0]))
                    i = j
                else:
                    i += 1
    # Crossing frames: the world place (walk plus the hull's motion)
    for a, b in zip(pts, pts[1:]):
        dt = max((b[0] - a[0]) / 1000, frame / 2)
        if a[7] != b[7]:
            d = math.hypot(b[3] - a[3], b[4] - a[4])
            if d <= 1.5 and d / dt / (walk + 1.5) > spike:
                spike, where["spike_cross"] = d / dt / (walk + 1.5), round(b[0])
        for k in (5, 6):
            j = abs(wrap(b[k] - a[k]))
            lim = max(20.0, 1000 * dt)
            if j / lim > cam:
                cam, where["cam"] = j / lim, (round(b[0]), round(j, 1))
    lines.append(f"{label}: film frames {len(pts)} frame {frame * 1000:.1f} ms: top {spike:.2f} x walk, back {back:.2f} px, "
                 f"stalls {stalls}, camera {cam:.2f} of its limit; {where}")
    if spike > MAX_SPIKE:
        fails.append(f"{label}: film: a frame at {spike:.2f} x the walk speed")
    if back > MAX_BACK:
        fails.append(f"{label}: film: steps back {back:.2f} px")
    if stalls > MAX_STALLS:
        fails.append(f"{label}: film: {stalls} still frames while moving")
    if cam > 1:
        fails.append(f"{label}: film: the camera jumped {where['cam'][1]} deg in a frame")
    return {"spike": round(spike, 2), "back": round(back, 2), "stalls": stalls, "cam": round(cam, 2)}


def trace_check(case, mode, ok, trs, end, lines, fails, label):
    """The server's ticks: where it ends, level changes, facing flips"""
    if not trs or not end:
        fails.append(f"{label}: no trace")
        return "fail", {}
    ons = [t["on"] == "1" for t in trs]
    cross = sum(1 for a, b in zip(ons, ons[1:]) if a != b)
    flips = []
    for a, b in zip(trs, trs[1:]):
        if a["k"] == b["k"] and a["k"] != "0" and a["wd"] in map(str, DIRS) and b["wd"] in map(str, DIRS):
            if abs(wrap(DIRS[int(a["wd"])] - DIRS[int(b["wd"])])) >= 135:
                flips.append(b["i"])
    att = [t["att"] == "1" for t in trs]
    e_on, e_tt, e_att = end["on"] == "1", end["tt"], end["att"] == "1"
    why = []
    rule = False
    if case in ("in_held", "in_diag", "float_in", "in_letgo", "in_drop"):
        if not (e_on and e_tt == "floor"):
            why.append(f"not on board at the end (on {end['on']}, {e_tt})")
        if cross != 1:
            why.append(f"{cross} level changes (want 1)")
        if case == "in_held" and e_on and end["dist_door"] == "0":
            why.append("stopped in the door")
    elif case in ("out_held", "out_diag"):
        if e_on or end["under_hull"] == "1":
            why.append(f"not off the ship at the end (on {end['on']}, under hull {end['under_hull']})")
        if cross != 1:
            why.append(f"{cross} level changes (want 1)")
    elif case == "in_tap":
        bad = []
        if not (e_on and e_tt == "floor"):
            bad.append(f"not on board at the end (on {end['on']}, {e_tt})")
        if cross != 1:
            bad.append(f"{cross} level changes (want 1)")
        if mode == "world" and bad:
            rule = True
            lines.append(f"{label}: by the tap rule (keys on board in the ship's frame): {'; '.join(bad)}")
        else:
            why += bad
    elif case == "step_off":
        if not any(not o for o in ons):
            why.append("never stepped off")
        if not (e_on and e_tt == "floor"):
            why.append(f"not back on board at the end (on {end['on']}, {e_tt})")
        if cross != 2:
            why.append(f"{cross} level changes (want 2)")
    elif case == "hold":
        first = next((i for i, a in enumerate(att) if a), None)
        if first is None:
            why.append("the click did not take hold")
        else:
            # Held from the click to the move away (the last key): the crawl round the corner
            last_key = max((i for i, t in enumerate(trs) if t["k"] not in ("0", "")), default=first)
            keys = [t["k"] for t in trs]
            away = keys[last_key]
            start_away = last_key
            while start_away > 0 and keys[start_away - 1] == away:
                start_away -= 1
            if not all(att[first:start_away]):
                lost = next(i for i in range(first, start_away) if not att[i])
                why.append(f"let go while crawling (tick {trs[lost]['i']} at {trs[lost]['t']})")
            t0 = trs[first]["t"].split(",")
            t1 = trs[max(first, start_away - 1)]["t"].split(",")
            if t0[0] == t1[0] or t0[1] == t1[1]:
                why.append(f"did not go round the corner ({trs[first]['t']} -> {trs[max(first, start_away - 1)]['t']})")
            if e_att or e_on:
                why.append(f"still held after moving away (on {end['on']} att {end['att']})")
            elif end["dr"] != "1" and trs[-1]["v"] == "-":
                why.append("let go but not drifting")
    elif case == "hold_board":
        if not any(att):
            why.append("the click did not take hold")
        if not (e_on and e_tt == "floor" and not e_att):
            why.append(f"not on board at the end (on {end['on']}, {e_tt}, att {end['att']})")
    if flips and case not in ("step_off",):
        why.append(f"facing flipped in the world at ticks {flips[:5]}")
    for w in why:
        fails.append(f"{label}: {w}")
    path = " ".join(f"{'s' if t['on'] == '1' else 'h'}{t['t']}{'*' if t['att'] == '1' else ''}" for i, t in enumerate(trs)
                    if i == 0 or (t["t"], t["on"]) != (trs[i - 1]["t"], trs[i - 1]["on"]))
    lines.append(f"{label}: start {ok.get('start')} k1 {ok.get('k1')} k2 {ok.get('k2')}; {cross} level changes; end {end}; path {path}")
    return ("rule" if rule else ("fail" if why else "pass")), {"cross": cross, "flips": len(flips)}


def run_case(drv, log, p, case, angle, motion, mode, view, walk, tick_s, lines, fails, dump=False):
    label = f"{case} {angle} {motion} {mode}"
    i = drv.send("pose", angle, motion)
    log.wait(rf"done {i}\b", 10)
    secs = FILM_S[case] + KEY_LEAD
    i = drv.send("case", case, int(secs / tick_s) + 12)
    m = log.wait(rf"ok {i}\b(.*)", 10)
    ok = kv(m[1])
    if " none " in m[0] + " ":
        lines.append(f"{label}: not set up ({m[1].strip()})")
        return {"case": case, "angle": angle, "motion": motion, "mode": mode, "result": "skip", "why": m[1].strip()}
    k1, k2 = int(ok.get("k1", 0)), int(ok.get("k2", 0))
    film = {}

    def track():
        try:
            if dump:
                film["dump"] = p.send("framedump", int(secs * 60), 400)
            else:
                film["rows"] = p.send("track", "-", int(secs * 1000), "eye")["rows"]
        except ProbeError as e:
            film["error"] = str(e)

    old_timeout = p.timeout
    p.timeout = secs + 20
    t = threading.Thread(target=track)
    t.start()
    # The keys a little after the film starts: frames before KEY_LEAD are the setup (a glide to the start place)
    time.sleep(KEY_LEAD)
    p.timeout = 5
    try:
        if case in ("in_held", "out_held"):
            drv.hold(k1, 1.4)
        elif case in ("in_diag", "out_diag"):
            drv.hold(k1, 1.2)
        elif case == "in_letgo":
            drv.hold(k1, 0.4)
            time.sleep(0.3)
            drv.hold(k1, 0.6)
        elif case == "in_drop":
            drv.down(k1)
            time.sleep(0.4)
            drv.up(k1 & ~k2)
            time.sleep(0.6)
            drv.up(k2)
        elif case == "in_tap":
            drv.hold(k1, 0.08)
            again = k2 if mode == "ship" else k1
            for _ in range(3):
                time.sleep(0.4)
                drv.hold(again, 0.08)
        elif case == "float_in":
            # The key the way it floats in; then (tg stops a drift beside the hull) the key towards the door from
            # where it is, as a player steers
            drv.hold(k1, 1.6)
            mb = log.wait(rf"back {drv.send('back')}\b(.*)", 5)
            kb = int(kv(mb[1]).get("k", "0"))
            if kb:
                drv.hold(kb, 1.2)
            else:  # On board already
                time.sleep(1.2)
        elif case == "step_off":
            # A tap off (one step), then the key back as soon as a player sees it (the camera's ease, 0.3 s)
            drv.hold(k1, 0.03)
            time.sleep(0.15)
            # The key towards the door from where it is now, as a player sees it (the ship's angle rounds otherwise)
            mb = log.wait(rf"back {drv.send('back')}\b(.*)", 5)
            kb = int(kv(mb[1]).get("k", "0"))
            drv.hold(kb or k2, 0.9)
        elif case in ("hold", "hold_board"):
            # A crossing ease from the case before; beside a moving hull no wait (it moves away or pushes the player)
            time.sleep(0.45 if motion == "still" else 0.0)
            # The hull turf's place now (the ship moved since the case began); a tick old when the click lands
            ma = log.wait(rf"aim {drv.send('aim')}\b(.*)", 5)
            aim = kv(ma[1]).get("click", "none")
            dx, dy = (float(v) for v in (aim if aim != "none" else ok["click"]).split(","))
            x, y = view[0] * 16 + dx * 32, view[1] * 16 - dy * 32
            try:
                picked = p.send("pick", x, y)
            except ProbeError as e:
                picked = {"error": str(e)}
            p.send("mouse", x, y, "left")
            lines.append(f"{label}: click at {x:.0f},{y:.0f} on {picked.get('name')!r} ({picked.get('atom')})")
            time.sleep(0.15)
            mw = log.wait(rf"holdwhy {drv.send('holdwhy')}\b(.*)", 5)
            lines.append(f"{label}: after the click: {mw[1].strip()}")
            time.sleep(0.15)
            if case == "hold":
                # Taps along the hull (a held key past the corner lets go: it moves away from the hull), round the
                # corner, along the next side, then a key away from the hull lets go
                mc = log.wait(rf"crawl {drv.send('crawl')}\b(.*)", 5)
                taps = int(kv(mc[1]).get("taps", ok["corner"]))
                # Held for the tiles to go (a let go runs on a quarter tile)
                if taps > 0:
                    drv.hold(k1, max(0.05, (taps - 0.55) / walk))
                    time.sleep(0.25)
                drv.hold(k2, (2 - 0.55) / walk)
                time.sleep(0.25)
                drv.hold(k1, 0.35)
            else:
                drv.hold(k1, 0.8)
    finally:
        p.timeout = old_timeout
    t.join(secs + 25)
    m_end = log.wait(rf"end {i}\b(.*)", secs + 15)
    end = kv(m_end[1])
    trs = []
    for ln in log.lines:
        mt = re.match(rf"tr {i} (\d+) (\d+) (.*)", ln)
        if mt:
            d = kv(mt[3])
            d["i"] = int(mt[1])
            trs.append(d)
    case_fails = []
    res, info = trace_check(case, mode, ok, trs, end, lines, case_fails, label)
    if dump and "dump" in film:
        import shutil
        src = p.dir / "framedump"
        dst = OUT / f"dump_{case}_{angle}_{motion}_{mode}"
        shutil.rmtree(dst, ignore_errors=True)
        shutil.copytree(src, dst)
        lines.append(f"{label}: frames dumped to {dst} ({film['dump']})")
    if "rows" in film:
        # Also by the case's id: a --repeat run keeps each film
        for name in (f"{case}_{angle}_{motion}_{mode}", f"{case}_{angle}_{motion}_{mode}_{i}"):
            (OUT / "films" / f"{name}.json").write_text(json.dumps(film["rows"]), "utf-8")
        info.update(film_check(tgdrift.frame_clock(film["rows"]), case, walk, lines, case_fails, label))
    elif not dump:
        case_fails.append(f"{label}: no film ({film.get('error')})")
    if case_fails and res != "rule":
        res = "fail"
    fails += case_fails
    print(f"  {label}: {res}" + (f"  ({'; '.join(f.split(': ', 1)[1] for f in case_fails)})" if case_fails else ""), flush=True)
    return {"case": case, "angle": angle, "motion": motion, "mode": mode, "result": res, "fails": case_fails, **info}


def table(results):
    out = []
    for mode in MODES:
        for case in CASES:
            row = [r for r in results if r["mode"] == mode and r["case"] == case]
            if not row:
                continue
            cells = []
            for a in ANGLES:
                rs = [r for r in row if r["angle"] == a]
                if rs:
                    cells.append(f"{a}: " + "/".join({"pass": "ok", "fail": "FAIL", "rule": "rule", "skip": "-"}[r["result"]] for r in rs))
            out.append(f"{mode:5} {case:10} " + "  ".join(cells))
    return "\n".join(out)


CAP = None  # runcap, set when run as a script
ROUND_S = 420.0  # a round start (compile cached, init, ready) when none was measured yet
CASE_OVERHEAD_S = 3.0  # pose, setup and checks around a case's film
END_MARGIN_S = 90.0  # stop, round logs, results
DOCK_S = 45.0


def item_key(it):
    return " ".join(map(str, it))


def spread(items):
    """Broad coverage first: the first angle/motion/mode of each case, then the second of each, ..."""
    import random, zlib
    by_case = {}
    for it in items:
        by_case.setdefault(it[0], []).append(it)
    for c, v in by_case.items():  # a fixed shuffle: angles, motions and modes mixed from the first picks on
        random.Random(zlib.crc32(c.encode())).shuffle(v)
    out = []
    for k in range(max((len(v) for v in by_case.values()), default=0)):
        for v in by_case.values():
            if k < len(v):
                out.append(v[k])
    return out


def est_s(state, it):
    if it[0] == "dock":
        return state.get("secs", {}).get("dock", DOCK_S)
    return state.get("secs", {}).get(it[0], FILM_S.get(it[0], 3.0) + KEY_LEAD + CASE_OVERHEAD_S)


def choose(items, state, budget_s, resume):
    """The items to run, most useful first, that fit budget_s (None: all). Failed last time first, then not run,
    then the rest; spread over cases, angles and motions."""
    done = state.get("done", {}) if resume else {}
    last = state.get("last", {})
    todo = [it for it in items if item_key(it) not in done]
    if budget_s is None:
        return todo
    failed = [it for it in todo if last.get(item_key(it)) == "fail"]
    new = [it for it in todo if item_key(it) not in last]
    rest = [it for it in todo if it not in failed and it not in new]
    out, used = [], 0.0
    for it in spread(failed) + spread(new) + spread(rest):
        s = est_s(state, it)
        if used + s <= budget_s:
            out.append(it)
            used += s
    return out


def main(a):
    game = Path(tground.opt(a, "--game", r"E:\GithubRepos\_agent-copies\tg-shuttles")).resolve()
    if any(game == f.resolve() for f in tground.FORBIDDEN):
        raise SystemExit(f"{game} is the user's own checkout: use a copy")
    angles = [int(x) for x in tground.opt(a, "--angles", ",".join(map(str, ANGLES))).split(",")]
    motions = tground.opt(a, "--motions", ",".join(MOTIONS)).split(",")
    modes = tground.opt(a, "--modes", ",".join(MODES)).split(",")
    cases = tground.opt(a, "--cases", ",".join(CASES)).split(",")
    dumps = {a[i + 1] for i, x in enumerate(a) if x == "--dump"}
    tag = tground.opt(a, "--tag", "")
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / "films").mkdir(exist_ok=True)
    tground.WORK = tground.OUT / f"board_world_{game.name}"
    log_path = odh.OUT / "od_server.log"
    attach = "--attach" in a
    resume = "--resume" in a
    repeat = int(tground.opt(a, "--repeat", 1))
    # The sweep: (case, angle, motion, mode[, repeat]) and a dock per mode; its state lets a later part go on
    items = [(c, ang, mo, md) + ((r,) if repeat > 1 else ()) for md in modes for ang in angles for mo in motions
             for r in range(repeat) for c in cases if c != "dock"]
    if "--no-dock" not in a:
        items += [("dock", 0, "still", md) for md in modes]
    sig = json.dumps([str(game), angles, motions, modes, cases, repeat, "--no-dock" in a,
                      sorted(a[i + 1] for i, x in enumerate(a) if x == "--define")])
    state_path = OUT / f"sweep_state{('_' + tag) if tag else ''}.json"
    state = odh.read_state(state_path)
    if state.get("sig") != sig:
        if resume and state.get("sig"):
            print("tgboard: --resume with another sweep (angles, cases, ...): starting it again", flush=True)
        state = {"sig": sig, "done": {}, "last": state.get("last", {}), "secs": state.get("secs", {}),
                 "round_s": state.get("round_s", ROUND_S)}
    elif not resume:
        state["done"] = {}
    cap_left = CAP.remaining() if CAP else 30 * 60
    budget = tground.opt(a, "--budget")
    budget_s = min(float(budget) * 60, cap_left) if budget else None
    if budget_s is None and not resume and not attach:
        need = state["round_s"] + sum(est_s(state, it) for it in items) + END_MARGIN_S
        if need > cap_left:
            budget_s = cap_left  # the sweep is cut into parts: run again with --resume
    if budget_s is not None:
        budget_s -= END_MARGIN_S + (0 if attach else state["round_s"])
    # By camera mode as before (a mode change just before a film would show in it), the dock last in its mode
    plan = sorted(choose(items, state, budget_s, resume), key=lambda it: (modes.index(it[3]), it[0] == "dock"))
    if budget_s is not None and budget_s <= 0:
        raise SystemExit(f"tgboard: a budget of {budget} min holds no case: a round start takes about "
                         f"{state['round_s'] / 60:.1f} min (--attach to a kept round needs none)")
    total_left = len([it for it in items if item_key(it) not in state["done"]])
    print(f"tgboard: {len(plan)} of {total_left} cases left in this part (sweep {len(items)}), about "
          f"{sum(est_s(state, it) for it in plan) / 60:.1f} min of cases"
          + ("" if attach else f" + {state['round_s'] / 60:.1f} min round start"), flush=True)
    odh.write_state(state_path, state)
    p = Probe("odprobe", timeout=10)
    t_start = time.time()
    if not attach:
        gb = tgdrift.free_gb()
        if gb < MIN_FREE_GB:
            raise SystemExit(f"tgboard: {gb:.1f} GB free, under {MIN_FREE_GB} GB: /tg/ not started")
        tground.make_work(game, extra=("tgboard_probe.dm",))
        work, dme = tground.WORK, tground.DME
        defines = ["CBT"] + [a[i + 1] for i, x in enumerate(a) if x == "--define"]
        fresh, why, record = odh.od_fresh(work / dme, defines)
        if not fresh:
            print(f"compiling {dme} ({why})...", flush=True)
            t0 = time.time()
            if odh.cmd_compile_od([str(work), dme, *sum((["-D", d] for d in defines), [])]) or not (work / dme).with_suffix(".json").exists():
                raise SystemExit("tgboard: FAIL OD compile failed")
            record()
            print(f"compiled in {time.time() - t0:.0f}s", flush=True)
        (work / "odb_cmd.txt").unlink(missing_ok=True)
        odh.cmd_stop(["od"])
        server = [str(work), "--json", (work / dme).with_suffix(".json").name, "--wait", "-> Ready"]
        client = [str(work), "--no-wait", "--cvar", p.cvar, "--cvar", "display.vsync=false"]
        # --debug: each drift body per tick in the server log (DRIFTDBG), the client's drift states in its log
        if "--debug" in a:
            server += ["--env", "OPENDREAM_DRIFT_DEBUG=1"]
            client += ["--cvar", "opendream.drift_debug=true"]
        odh.cmd_od_server(server)
        log = Log(log_path)
        log.pos = 0
        odh.cmd_od_client(client)
    else:
        work = tground.WORK
        log = Log(log_path)
        log.pos = 0
    fails, lines, results = [], [], []
    alive = lambda: odh.alive(odh.load().get("od_server"))  # noqa: E731
    camera0 = None
    partial = ""
    try:
        m = log.wait(r"(ready|FAIL) (.*)", 1500, alive)
        if m[1] == "FAIL":
            raise SystemExit(f"tgboard: FAIL {m[2]}")
        ready = kv(m[2])
        view = [int(v) for v in ready["view"].split(",")]
        walk = 10 / float(ready["walk_delay"])
        tick_s = float(ready["tick_lag"]) / 10
        print(f"  ready: {m[2]}", flush=True)
        lines.append(f"ready: {m[2]}")
        if not attach:
            state["round_s"] = round(time.time() - t_start, 1)
        drv = Driver(work, log, p)
        try:
            camera0 = p.send("getcvar", "opendream.shuttle_camera")["value"]
        except ProbeError:
            camera0 = None
        cur_mode = None
        for n_it, it in enumerate(plan):
            case, angle, motion, mode = it[:4]
            left = CAP.remaining() if CAP else 1e9
            if left < est_s(state, it) + END_MARGIN_S:
                partial = f"{len(plan) - n_it} cases of this part not run: {left / 60:.1f} min left on the cap"
                print(f"  {partial}", flush=True)
                break
            if mode != cur_mode:
                p.send("cvar", "opendream.shuttle_camera", MODES[mode])
                cur_mode = mode
            t_it = time.time()
            if case == "dock":
                i = drv.send("dock")
                md = log.wait(rf"docked {i}\b(.*)", 30)
                d = kv(md[1])
                good = d.get("docked") == "1" and d.get("on_station") == "1" and d.get("tt") == "floor" and d.get("held_on_ship") == "1"
                lines.append(f"dock {mode}: {md[1].strip()}")
                print(f"  dock {mode}: {'pass' if good else 'fail'} {md[1].strip()}", flush=True)
                res = {"case": "dock", "angle": 0, "motion": "still", "mode": mode, "result": "pass" if good else "fail"}
                if not good:
                    fails.append(f"dock {mode}: {md[1].strip()}")
                i = drv.send("launch")
                log.wait(rf"done {i}\b", 40)
            else:
                dump = f"{case}:{angle}:{motion}:{mode}" in dumps
                try:
                    res = run_case(drv, log, p, case, angle, motion, mode, view, walk, tick_s, lines, fails, dump)
                except (TimeoutError, ProbeError) as e:
                    fails.append(f"{case} {angle} {motion} {mode}: {e}")
                    res = {"case": case, "angle": angle, "motion": motion, "mode": mode, "result": "fail", "fails": [str(e)]}
                    print(f"  {case} {angle} {motion} {mode}: error {e}", flush=True)
            results.append(res)
            dt = time.time() - t_it
            secs = state.setdefault("secs", {})
            secs[case] = round((secs[case] + dt) / 2, 2) if case in secs else round(dt, 2)
            state["done"][item_key(it)] = res
            state["last"][item_key(it)] = res["result"]
            odh.write_state(state_path, state)
        if "--lightcheck" in a and not partial:
            # Last: it leaves a level SSmapping does not know
            ml = log.wait(rf"lightplanes {drv.send('lightplanes')}\b(.*)", 20)
            good = kv(ml[1]).get("ok") == "1"
            lines.append(f"lightplanes: {ml[1].strip()}")
            print(f"  lightplanes: {'pass' if good else 'fail'} {ml[1].strip()}", flush=True)
            results.append({"case": "lightplanes", "angle": 0, "motion": "still", "mode": "ship", "result": "pass" if good else "fail"})
            if not good:
                fails.append(f"lightplanes: {ml[1].strip()}")
    finally:
        if camera0 is not None:
            try:
                p.send("cvar", "opendream.shuttle_camera", camera0)
            except ProbeError:
                pass
        if "--keep" not in a:
            try:
                Driver(work, log, p).send("quit")
            except OSError:
                pass
            odh.cmd_stop(["od"])
    counts = {}
    for path in (tground.round_logs(game, t_start) if not attach else []):
        for ln in path.read_text("utf-8", "replace").splitlines():
            rm = tground.RUNTIME_RX.search(ln)
            if rm:
                k = tground.cause_key(rm[1])
                counts[k] = counts.get(k, 0) + 1
    for k, n in sorted(counts.items(), key=lambda x: -x[1])[:30]:
        lines.append(f"runtime {n:4}  {k[:200]}")
    lines.append(f"runtimes {sum(counts.values())} ({len(counts)} causes)")
    suffix = f"_{tag}" if tag else ""
    (OUT / f"metrics{suffix}.txt").write_text("\n".join(lines) + "\n", "utf-8")
    left = [it for it in items if item_key(it) not in state["done"]]
    if resume or left:  # the whole sweep so far, all parts
        results = list(state["done"].values()) + [r for r in results if r["case"] == "lightplanes"]
    (OUT / f"results{suffix}.json").write_text(json.dumps(results, indent=1), "utf-8")
    tab = table(results)
    (OUT / f"table{suffix}.txt").write_text(tab + "\n", "utf-8")
    print(tab)
    print(f"  runtimes {sum(counts.values())}")
    n = {k: sum(1 for r in results if r["result"] == k) for k in ("pass", "fail", "rule", "skip")}
    print(f"  {n}")
    if left:
        nxt = "--resume" + (" --attach" if "--keep" in a else "")
        print(f"tgboard: PARTIAL {len(items) - len(left)}/{len(items)} cases done ({n['fail']} fail so far); "
              f"next part: the same arguments with {nxt} (state {state_path.name})")
        return 3
    if fails or n["fail"]:
        print("tgboard: FAIL")
        return 1
    print("tgboard: OK")
    return 0


if __name__ == "__main__":
    import runcap
    CAP = runcap.start("tgboard")
    sys.exit(main(sys.argv[1:]))
