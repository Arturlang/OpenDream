"""Client case shuttlesight (scenes/shuttlesight, SHUTTLE-7): sight across a flying ship's hull in world space.

The client's drawn targets (probe screen sprites by name) and the server's view() of the player (world.log "seen")
must be the same set, and match the expected set where the scene's walls decide it. No real input.
"""
import math, os, time

from shuttle_cases import fly_log, wait_log

TARGETS = ("aboard", "behind", "front", "gap", "near")


def server_seen(p):
    mark = len(fly_log(0))
    p.command("seen")
    got = wait_log("seen", mark, 5)
    if not got:
        return None
    out = {}
    for part in got:
        k, _, v = part.partition("=")
        out[k] = set() if v == "-" else set(v.split(","))
    return out


def client_seen(p):
    names = {s.get("name") for s in p.screen()["sprites"]}
    return {t for t in TARGETS if t in names}


def check(p, case, label, want_seen=(), want_hidden=(), timeout=3.0):
    """Waits until the client and server agree and match; gives the fails of the last look"""
    end = time.time() + timeout
    while True:
        fails = []
        srv = server_seen(p)
        cli = client_seen(p)
        if srv is None:
            fails.append(f"{case}: {label}: no answer from the server")
        else:
            for k in ("view", "hearers", "in"):
                if srv[k] != cli:
                    fails.append(f"{case}: {label}: server {k}() {sorted(srv[k])}, client draws {sorted(cli)}")
            if srv["oview"] != srv["view"]:
                fails.append(f"{case}: {label}: oview() {sorted(srv['oview'])} is not view() {sorted(srv['view'])}")
        for t in want_seen:
            if t not in cli:
                fails.append(f"{case}: {label}: client does not draw {t}")
            if srv and t not in srv["view"]:
                fails.append(f"{case}: {label}: {t} not in view() on the server")
        for t in want_hidden:
            if t in cli:
                fails.append(f"{case}: {label}: client draws {t} (behind a wall)")
            if srv and t in srv["view"]:
                fails.append(f"{case}: {label}: {t} in view() on the server (behind a wall)")
        if not fails or time.time() > end:
            print(f"  {case}: {label}: client {sorted(cli)}, server {srv}")
            return fails
        time.sleep(0.2)


def server_tiles(p):
    """The turf names in view() and in range() of the player (scene verb tiles)"""
    mark = len(fly_log(0))
    p.command("tiles")
    got = wait_log("tiles", mark, 5)
    if not got:
        return None
    out = {}
    for part in got:
        k, _, v = part.partition("=")
        out[k] = set() if v == "-" else set(v.split(","))
    return out


def client_tiles(p):
    """The turfs the client draws (each turf is named h<x>_<y> or s<x>_<y>)"""
    names = {s.get("name") or "" for s in p.screen()["sprites"]}
    return {n for n in names if len(n) > 1 and n[0] in "hs" and n[1].isdigit()}


def tiles_check(p, case, label, timeout=4.0, see_all=False):
    """The client draws, of the turfs in range(), exactly the turfs in view() (waits for the two to settle).
    see_all: view() must be every turf of range() less the covered ones (a rider of a moving ship, BYOND's mode)."""
    end = time.time() + timeout
    while True:
        srv = server_tiles(p)
        cli = client_tiles(p)
        if srv is None:
            fails = [f"{case}: {label}: no answer from the server"]
        else:
            drawn = cli & (srv["range"] - srv.get("covered", set()))
            extra, missing = sorted(drawn - srv["view"]), sorted(srv["view"] - drawn)
            fails = [] if not extra and not missing else [
                f"{case}: {label}: client draws {len(extra)} turfs not in view() {extra[:8]}, misses {len(missing)} "
                f"of view() {missing[:8]} (view {len(srv['view'])}, range {len(srv['range'])})"]
            hidden = sorted(srv["range"] - srv.get("covered", set()) - srv["view"])
            if see_all and hidden:
                fails.append(f"{case}: {label}: {len(hidden)} turfs of range() hidden, want none {hidden[:8]}")
        if not fails or time.time() > end:
            n = len(srv["view"]) if srv else 0
            print(f"  {case}: {label}: view() {n} turfs, client {'agrees' if not fails else 'differs'}")
            return fails
        time.sleep(0.3)


def run_driftsight(case, golden, odh, Probe, ProbeError):
    """MOVE-67, the user: "pixel movement can let you see black tiles". Scene driftsight: the player rests in a gap of
    a wall row, 0.3 tile north or south of the gap's centre (od_drift Trail). Its loc stays the gap: the client's
    drawn turfs must be the server's view() from there (the client took the tile under the eye's place rounded
    down, the tile south of the gap, and hid the north side)."""
    p = Probe("odprobe", timeout=10)
    odh("scene", "driftsight", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        fails += tiles_check(p, case, "at the gap's centre")
        for vy, label in ((-2, "0.3 south"), (2, "0.3 north")):
            p.command("home")
            time.sleep(0.3)
            mark = len(fly_log(0))
            p.command(f"rest {vy} 3")
            got = wait_log("rested", mark, 5)
            print(f"  {case}: {label}: {got}")
            fails += tiles_check(p, case, f"at rest {label} of the gap's centre")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_driftdash(case, golden, odh, Probe, ProbeError):
    """MOVE-67, the user: "dashed and got pulled back, but i think it instantly pulled me back before i could see"
    (ninja dash while drifting). Scene driftdash: the player's drifting mob is put 5 tiles away across its drift, then
    5 back against it. Film (track xy): after each jump the drawn mob must not come back toward where it jumped
    from; server: a tick after each dash it is at the target."""
    p = Probe("odprobe", timeout=12)
    odh("scene", "driftdash", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar, "--cvar", "display.vsync=false")
    fails = []
    try:
        p.wait_ready()
        mark = len(fly_log(0))
        reply = p.send("track", "mob", 4000, "xy")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    pts = []
    for row in reply["rows"]:
        ents = row[1:]
        if len(ents) == 1:
            _nid, wx, wy, px, py = ents[0]
            pts.append((row[0], wx + px / 32, wy + py / 32))
    jumps = backs = 0
    for i in range(1, len(pts)):
        t0, x0, y0 = pts[i - 1]
        t1, x1, y1 = pts[i]
        if (x1 - x0) ** 2 + (y1 - y0) ** 2 < 1.5 ** 2:
            continue
        jumps += 1
        for t, x, y in pts[i + 1:]:
            if t - t1 > 250:
                break
            if (x - x0) ** 2 + (y - y0) ** 2 < (x - x1) ** 2 + (y - y1) ** 2:
                backs += 1
                fails.append(f"{case}: jump at {t1:.0f} ms from {x0:.2f},{y0:.2f} to {x1:.2f},{y1:.2f}: drawn back at "
                             f"{x:.2f},{y:.2f} after {t - t1:.0f} ms")
                break
    print(f"  {case}: {len(pts)} frames, {jumps} jumps, {backs} drawn back")
    if jumps < 4:
        fails.append(f"{case}: only {jumps} jumps filmed")
    for ln in fly_log(mark):
        if "world.log: dash " not in ln:
            continue
        text = ln.split("world.log: ", 1)[1]
        print(f"  {case}: {text}")
        to = text.split(" to ", 1)[1].split(":", 1)[0].split(",")
        one = text.split("a tick ", 1)[1].split(",")[:2]
        if abs(float(one[1]) - float(to[1])) > 0.01 or abs(float(one[0]) - float(to[0])) > 0.6:
            fails.append(f"{case}: server: {text}")
    return fails[:6]


STILL_WAIT = 0.4  # s: a ship counts as moving for 0.25 s after its pose last changed (SightMotion.Hold)


def ship_moves(p):
    """The ship's pose changes from tick to tick (a ship pressed against the station by a slow push stays put: it is
    still, for sight too)"""
    mark = len(fly_log(0))
    p.command("tilelog 3")
    film = server_film(mark, 3, timeout=5)
    return len({row.get("ship") for _, row in film}) > 1


def agreement(p, case, label="", byond=True):
    """Eye on board and at two station spots, the ship at 0, 90, 180 and 33 degrees, still, moving and turning: of the
    turfs in range() (less those under the hull) the client draws exactly view(). BYOND's mode: a rider of the moving
    ship sees all of them."""
    fails = []
    for a in (0, 90, 180, 33):
        for eye, put, pose in (("on board", "put 21 20 2", f"pose 19 20 {a}"), ("station 15,24", "put 15 24 1", f"pose 21 21 {a}"),
                               ("station 14,20", "put 14 20 1", f"pose 19 20 {a}")):
            p.command("motion 0 0 0")
            p.command(pose)
            p.command(put)
            time.sleep(STILL_WAIT)
            fails += tiles_check(p, case, f"{label}{eye}, {a} degrees, still")
            rider = byond and eye == "on board"
            p.command("motion 0.01 0 0")
            fails += tiles_check(p, case, f"{label}{eye}, {a} degrees, moving", see_all=rider and ship_moves(p))
            p.command("motion 0 0 0.3")
            fails += tiles_check(p, case, f"{label}{eye}, {a} degrees, turning", see_all=rider and ship_moves(p))
    p.command("motion 0 0 0")
    return fails


POSE_LAG_MAX = 0.01  # tiles: the hidden tiles follow the ship as drawn, not the server's last pose


def pose_lag(p, case, label):
    """The ship drifts and turns, eye on the station: in each frame sampled the hidden tiles were worked out with the
    ship where it is drawn (probe ray_pose_lag, tiles). Else the hidden tiles jump at each server tick (20 Hz) while
    the hull is drawn ahead, smoothly."""
    p.command("pose 21 21 33")
    p.command("put 15 24 1")
    p.command("motion 1.5 0.5 12")
    time.sleep(0.5)
    lags = []
    for _ in range(25):
        lags.append(float(p.send("status").get("ray_pose_lag") or 0))
        time.sleep(0.07)
    p.command("motion 0 0 0")
    line = f"{label}, ship drifting and turning: pose lag of the hidden tiles, most {max(lags):.4f} tiles"
    print(f"  {case}: {line}")
    return [f"{case}: {line} (want under {POSE_LAG_MAX})"] if max(lags) > POSE_LAG_MAX else []


def run_raysight(case, golden, odh, Probe, ProbeError):
    """PERF-11 B, the SS14 vision mode (od_sight_rays), scenes/shuttlesight: the server's view() and the client's drawn
    turfs are the same set (every turf in range()), eye on board and on the station, the ship at 0, 90, 180 and 33
    degrees, still, moving and turning. From the station the moving hull hides "aboard" in this mode; in BYOND's mode it
    hides nothing while it moves, and hides "aboard" again once stopped."""
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlesight", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.command("rays 1")
        fails += agreement(p, case, byond=False)
        p.command("pose 21 21 0")
        p.command("put 15 24 1")
        p.command("motion 0.01 0 0")
        fails += check(p, case, "rays, station 15,24, ship moving, 0 degrees", (), ("aboard",))
        p.command("motion 0 0 0")
        fails += pose_lag(p, case, "rays")
        p.command("rays 0")
        p.command("pose 21 21 0")
        p.command("put 15 24 1")
        p.command("motion 0.01 0 0")
        fails += check(p, case, "BYOND view, station 15,24, ship moving, 0 degrees", ("aboard",), ())
        p.command("motion 0 0 0")
        fails += check(p, case, "BYOND view, station 15,24, ship stopped, 0 degrees", (), ("aboard",))
        fails += pose_lag(p, case, "BYOND view")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def parse_names(v):
    return set() if v in ("-", "") else set(v.split(","))


def server_film(mark, n, timeout=20):
    """The "tl" lines of a tilelog: [(seconds, {key: set})]"""
    end = time.time() + timeout
    while time.time() < end:
        lines = [ln.split("world.log: tl ", 1)[1] for ln in fly_log(mark) if "world.log: tl " in ln]
        if len(lines) >= n:
            break
        time.sleep(0.2)
    out = []
    for ln in lines:
        parts = ln.split()
        row = {}
        for part in parts[1:]:
            k, _, v = part.partition("=")
            row[k] = v if k in ("at", "ship") else parse_names(v)
        out.append((float(parts[0]) / 10, row))
    return out


def client_film(rows):
    """Probe "track - MS sight" rows: [(seconds, drawn set)] at each change"""
    out, now = [], set()
    for ms, _, added, removed in rows:
        now = (now - parse_names(removed)) | parse_names(added)
        out.append((ms / 1000, {n for n in now if len(n) > 1 and n[0] in "hs" and n[1].isdigit()}))
    return out


def flips(film, keep, window=0.5):
    """Changes of seen state of the tiles in keep, and oscillations: a change undone within window seconds.
    film: [(t, seen set)] at each change. Gives {"h": (changes, osc), "s": (changes, osc)}, places of the oscillations."""
    last = {}
    changes = {"h": 0, "s": 0}
    osc = {"h": 0, "s": 0}
    where = []
    prev = None
    for t, seen in film:
        if prev is None:
            prev = seen
            continue
        for name in (seen ^ prev) & keep:
            k = name[0]
            changes[k] += 1
            if name in last and t - last[name] < window:
                osc[k] += 1
                where.append(f"{name}@{last[name]:.2f}-{t:.2f}{'+' if name in seen else '-'}")
            last[name] = t
        prev = seen
    return {k: (changes[k], osc[k]) for k in changes}, where


def run_sightwobble(case, golden, odh, Probe, ProbeError, cvars=()):
    """Sight across a moving ship: films of the hidden tiles while the ship drifts and turns (and the rider walks, in
    measure mode); the client per frame (probe track sight), the server's view() per tick (verb tilelog), for the rider
    and a watcher on the station. Counts changes and oscillations (a tile that changes and changes back within the
    window) of tiles that stay in range() and are never under the hull. BYOND's mode: a moving ship's walls hide
    nothing and its rider sees its whole range. Fails on any oscillation, when the rider of the moving ship misses a
    turf, and when station tiles change from the station while the ship moves. The still ship at an angle: the rider
    walks (BYOND's rule across grids), no oscillation. ODH_SIGHT_SECS / SPEED / ANGLES / ONLY ("all": the walk on the
    moving ship too) / WINDOW set measure mode: numbers only."""
    p = Probe("odprobe", timeout=15)
    odh("scene", "shuttlesight", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar, *sum((["--server-cvar", c] for c in cvars), []))
    fails = []
    total = {}
    env = os.environ
    measure = any(k in env for k in ("ODH_SIGHT_SECS", "ODH_SIGHT_SPEED", "ODH_SIGHT_ANGLES", "ODH_SIGHT_ONLY", "ODH_SIGHT_WINDOW"))
    secs = float(env.get("ODH_SIGHT_SECS", "2"))
    sp = float(env.get("ODH_SIGHT_SPEED", "4"))
    window = float(env.get("ODH_SIGHT_WINDOW", "0.3"))
    angles = [int(x) for x in env.get("ODH_SIGHT_ANGLES", "0 90 180 33").split()]
    only = env.get("ODH_SIGHT_ONLY", "drift,turn,walk still")
    only = "" if only == "all" else only
    try:
        p.wait_ready()
        # The sprite caches' exact checks run through the films
        p.send("spritecache", "verify", "on")
        p.send("keptsort", "verify", "on")
        for a in angles:
            r = math.radians(a)
            c, s = math.cos(r), math.sin(r)
            eye = min(((x, y) for x in range(21, 26) for y in range(18, 23)),
                      key=lambda t: 21 + (t[0] - 23) * c - (t[1] - 20) * s)
            for label, put, pose, motion, walk in (
                    ("board drift", f"put {eye[0]} {eye[1]} 2", f"pose 21 20 {a}", f"motion {0.3 * sp} {0.15 * sp} 0", False),
                    ("board turn", f"put {eye[0]} {eye[1]} 2", f"pose 21 20 {a}", f"motion 0 0 {6 * sp}", False),
                    ("board walk still", "put 22 19 2", f"pose 21 20 {a}", "motion 0 0 0", True),
                    ("board walk", "put 22 19 2", f"pose 21 20 {a}", f"motion {0.2 * sp} {0.1 * sp} 0", True),
                    ("station drift", "put 15 24 1", f"pose 21 21 {a}", f"motion {0.3 * sp} {0.15 * sp} 0", False),
                    ("station turn", "put 15 24 1", f"pose 21 21 {a}", f"motion 0 0 {6 * sp}", False)):
                if only and not any(o in label for o in only.split(",")):
                    continue
                p.command("motion 0 0 0")
                p.command(pose)
                p.command(put)
                p.command("watch 15 24")
                p.command(motion)
                time.sleep(0.6)
                if walk:
                    walk_mark = len(fly_log(0))
                    # A step each 8 ticks (0.4 s): a tile a step shows and the next hides is not an oscillation
                    delay = 8 if label.endswith("still") else 3
                    p.command(f"patrol {int(secs * 20 / delay)} {delay}")
                mark = len(fly_log(0))
                n = int(secs * 20)
                p.command(f"tilelog {n}")
                old = p.timeout
                p.timeout = secs + 15
                try:
                    got = p.send("track", "-", int(secs * 1000), "sight")
                finally:
                    p.timeout = old
                srv = server_film(mark, n)
                if walk:
                    wait_log("patrol done", walk_mark, 5)
                p.command("motion 0 0 0")
                if not srv:
                    fails.append(f"{case}: {a} {label}: no server film")
                    continue
                covered = set().union(*(row.get("covered", set()) for _, row in srv))
                keep = set.intersection(*(row["range"] for _, row in srv)) - covered
                cli = client_film(got["rows"])
                res = {"client": flips(cli, keep, window), "server": flips([(t, row["view"]) for t, row in srv], keep, window)}
                if "wview" in srv[0][1]:
                    wkeep = set.intersection(*(row["wrange"] for _, row in srv)) - covered
                    res["watcher"] = flips([(t, row["wview"]) for t, row in srv], wkeep, window)
                if not measure:
                    for who, (counts, where) in res.items():
                        if any(o for _, o in counts.values()):
                            fails.append(f"{case}: {a} deg {label}: {who}: tiles change back within {window} s: {where[:6]}")
                    if label in ("board drift", "board turn"):
                        # The rider of a moving ship sees every turf of its range, all the film
                        for who, film in (("client", cli), ("server", [(t, row["view"]) for t, row in srv])):
                            unseen = set().union(*(keep - seen for _, seen in film))
                            if unseen:
                                fails.append(f"{case}: {a} deg {label}: {who}: the rider of the moving ship does not see "
                                             f"{len(unseen)} turfs {sorted(unseen)[:6]}")
                    if not label.endswith("still"):
                        # The moving hull hides no station tile from the station (the watcher's or the eye's)
                        for who in ("watcher",) if label.startswith("board") else ("client", "server"):
                            if who in res and res[who][0]["h"][0]:
                                fails.append(f"{case}: {a} deg {label}: {who}: station tiles change "
                                             f"{res[who][0]['h'][0]} times while the ship moves")
                line = []
                for who, ((counts, where)) in res.items():
                    line.append(f"{who} " + " ".join(f"{k} {ch}/{o}" for k, (ch, o) in counts.items()))
                    for k, (ch, o) in counts.items():
                        tc, to = total.get((label, who, k), (0, 0))
                        total[(label, who, k)] = (tc + ch, to + o)
                print(f"  {case}: {a:3} deg {label:13}: frames {got.get('frames')}, kept {len(keep)}; "
                      + "; ".join(line) + "  (changes/oscillations)")
                for who in res:
                    if res[who][1]:
                        print(f"      {who} oscillating: {res[who][1][:8]}")
        cache = p.send("spritecache", "verify", "get")
        kept = p.send("keptsort", "verify", "get")
        print(f"  {case}: sprite cache compared {cache['compared']}, mismatches {cache['mismatches']}; "
              f"kept sort compared {kept['compared']}, differ {kept['differ']}")
        if cache["mismatches"] or kept["differ"]:
            fails.append(f"{case}: sprite cache mismatches {cache['mismatches']} ({cache['last']}), kept sort differ {kept['differ']}")
        p.send("spritecache", "verify", "off")
        p.send("keptsort", "verify", "off")
        print(f"  {case}: totals (changes/oscillations over {secs:.0f} s films):")
        for (label, who, k), (ch, o) in sorted(total.items()):
            print(f"      {label:13} {who:8} {k}: {ch}/{o}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails, total


def drawn_of(p, srv):
    """The turfs a client draws of those in range() less the covered ones"""
    return client_tiles(p) & (srv["range"] - srv.get("covered", set()))


def picture_check(p, case, label, want, srv, timeout=4.0):
    """The client draws exactly want (of range() less covered); waits for it to settle"""
    end = time.time() + timeout
    while True:
        drawn = drawn_of(p, srv)
        if drawn == want or time.time() > end:
            break
        time.sleep(0.3)
    if drawn == want:
        return []
    return [f"{case}: {label}: draws {len(drawn - want)} turfs too many {sorted(drawn - want)[:6]}, "
            f"{len(want - drawn)} too few {sorted(want - drawn)[:6]}"]


def run_sightpicture(case, golden, odh, Probe, ProbeError):
    """Each player's own picture rule (od_sight_picture_choice), two clients on one server, eyes at one place: player A
    picks BYOND's picture, player B the SS14 one. With picks allowed each client draws by its own pick whatever the
    server's rule, and the server's view() is the same for both mobs and follows the server's rule only. Picks taken
    back: both draw the server's rule."""
    pa, pb = Probe("odprobe", timeout=10), Probe("odprobeB", timeout=10)
    odh("scene", "shuttlesight", 624, 647, "--od-only", "--wait", 0, "--cvar", pa.cvar)
    fails = []
    try:
        pa.wait_ready()
        odh("od-client", ".", "--scene", "--second", "--username", "Player2", "--no-wait", "--cvar", pb.cvar)
        pb.wait_ready()
        pa.set_cvar("opendream.sight_picture", "false")
        pb.set_cvar("opendream.sight_picture", "true")
        pa.command("choice 1")
        differs = 0
        # Still ships: a moving hull changes view() between the looks (agreement in motion: shuttlesight, raysight)
        for a in (0, 90, 180, 33):
            for eye, put, pose in (("station 15,24", "put 15 24 1", f"pose 21 21 {a}"),
                                   ("station 14,20", "put 14 20 1", f"pose 19 20 {a}"),
                                   ("on board", "put 21 20 2", f"pose 19 20 {a}")):
                for motion in ("motion 0 0 0",):
                    label = f"{eye}, {a} deg"
                    pa.command("motion 0 0 0")
                    pa.command(pose)
                    pa.command(put)
                    pb.command(put)
                    pa.command(motion)
                    time.sleep(0.5)
                    sets = {}
                    for rule in (0, 1):
                        pa.command(f"rays {rule}")
                        time.sleep(0.4)
                        sa, sb = server_tiles(pa), server_tiles(pb)
                        if not sa or not sb:
                            fails.append(f"{case}: {label}: no answer from the server")
                            continue
                        if sa["view"] != sb["view"]:
                            fails.append(f"{case}: {label}, server rule {rule}: view() differs between the two mobs")
                        sets[rule] = sa
                    if len(sets) < 2:
                        continue
                    byond, rays = sets[0]["view"], sets[1]["view"]
                    differs += byond != rays
                    for rule in (0, 1):
                        pa.command(f"rays {rule}")
                        time.sleep(0.4)
                        fails += picture_check(pa, case, f"{label}, server rule {rule}, A (BYOND pick)", byond, sets[0])
                        fails += picture_check(pb, case, f"{label}, server rule {rule}, B (SS14 pick)", rays, sets[1])
                    print(f"  {case}: {label}: BYOND view {len(byond)}, rays view {len(rays)}, differ {len(byond ^ rays)}")
        if not differs:
            fails.append(f"{case}: BYOND's and the SS14 rule gave the same turfs in every state: the check proves nothing")
        # Picks taken back: both pictures follow the server's rule
        pa.command("choice 0")
        pa.command("pose 21 21 0")
        pa.command("put 15 24 1")
        pb.command("put 15 24 1")
        for rule in (0, 1):
            pa.command(f"rays {rule}")
            time.sleep(0.4)
            srv = server_tiles(pa)
            if srv:
                fails += picture_check(pa, case, f"no picks, server rule {rule}, A", srv["view"], srv)
                fails += picture_check(pb, case, f"no picks, server rule {rule}, B", srv["view"], srv)
        pa.command("rays 0")
        pa.command("motion 0 0 0")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            odh("stop", "od-client2")
        except RuntimeError:
            pass
    return fails


def run_shuttlesight(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlesight", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        # On board at host 17,20, looking out of the hole: the station wall at x 13 hides "behind"
        p.command("pose 19 20 0")
        p.command("put 21 20 2")
        fails += check(p, case, "on board, 0 degrees", ("front", "aboard"), ("behind", "gap"))
        srv = server_seen(p)
        if srv and srv["range"] != set(TARGETS):
            fails.append(f"{case}: on board: range() {sorted(srv['range'])}, want all {sorted(TARGETS)}")
        # Turned: the station wall still hides "behind"
        p.command("pose 19 20 10")
        fails += check(p, case, "on board, 10 degrees", (), ("behind",))
        # From the station: the hull hides the inside; the hole shows it
        p.command("pose 19 20 0")
        p.command("put 15 24 1")
        fails += check(p, case, "station 15,24, 0 degrees", ("front",), ("aboard",))
        p.command("put 14 20 1")
        fails += check(p, case, "station 14,20 at the hole, 0 degrees", ("front", "aboard"), ("behind",))
        p.command("pose 21 20 30")
        p.command("put 15 24 1")
        fails += check(p, case, "station 15,24, 30 degrees", ("front",), ())

        # BYOND's mode: while the ship moves its walls hide nothing and its rider sees all of its range (the station's
        # walls too); stopped, walls block again, both ways.
        # The ship over space east of the station (pivot 21,20); the eye on the floor tile nearest the station.
        # "near" (12,20) is behind the station wall, in the eye's view rect at each angle.
        for a in (0, 90, 180, 33):
            r = math.radians(a)
            c, s = math.cos(r), math.sin(r)
            eye = min(((x, y) for x in range(21, 26) for y in range(18, 23)),
                      key=lambda t: 21 + (t[0] - 23) * c - (t[1] - 20) * s)
            p.command(f"pose 21 20 {a}")
            p.command(f"put {eye[0]} {eye[1]} 2")
            p.command("motion 0.01 0 0")
            fails += check(p, case, f"on board at {eye}, moving, {a} degrees", ("aboard", "near"), ())
            fails += tiles_check(p, case, f"on board at {eye}, moving, {a} degrees, every turf", see_all=True)
            p.command("motion 0 0 0")
            fails += check(p, case, f"on board at {eye}, stopped, {a} degrees", ("aboard",), ("near",))
        p.command("pose 19 20 0")
        p.command("put 21 20 2")
        fails += check(p, case, "on board, stopped again, 0 degrees", ("front", "aboard"), ("behind", "gap"))
        for a in (0, 90, 180, 33):
            p.command(f"pose 21 21 {a}")
            p.command("put 15 24 1")
            p.command("motion 0.01 0 0")
            fails += check(p, case, f"station 15,24, ship moving, {a} degrees", ("aboard",), ())
            p.command("motion 0 0 0")
            fails += check(p, case, f"station 15,24, ship stopped, {a} degrees", (), ("aboard",))
        p.command("pose 21 21 0")
        fails += check(p, case, "station 15,24, ship stopped, 0 degrees", (), ("aboard",))
        # Every turf in range(): the client draws exactly view() (BYOND's rule; raysight does the SS14 mode)
        fails += agreement(p, case)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
