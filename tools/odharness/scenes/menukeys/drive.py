"""Drive the menukeys scene on one engine: open the right-click menu on the tile east of the player, press the
step's keys, and print the menus open after them and the verbs that ran.
BYOND: the real mouse opens the menu (a native menu: DreamSeeker must be in front, nothing else moving the mouse),
real keys go to it; a refused key stops the run with exit 3, so no golden is written from it. OD: the probe opens
the menu ("context") and sends the keys ("keys", no real keyboard), "menus" reads it.

    python -I drive.py <od|by> [step ...]

Run the scene first (OD with --cvar opendream.test_probe_dir=odprobe, slot name from ODH_SLOT). Prints per step:
    N menus=<json>   the open menus left to right: [{"items": [...], "hilite": index or -1}]
    N calls=<json>   the verbs that ran: "Verb target"
    N keys=<json>    the keys the game got (the scene's Any macro)
"""
import json, re, subprocess, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
ODH = HERE.parents[1] / "odh.py"
sys.path.insert(0, str(HERE.parents[1]))
from probe import Probe, ProbeError  # noqa: E402

ENGINE = sys.argv[1]
ONLY = {int(x) for x in sys.argv[2:]}
EVENTS = HERE / f"events_{'od' if ENGINE == 'od' else 'byond'}.txt"

# The menu: pear, plum, banana, floor. Each submenu: Alpha, Another, Beta, Gamma.
STEPS = {
    1: ("b", "one entry starts with b"),
    2: ("p", "two entries start with p"),
    3: ("pp", "p twice"),
    4: ("p{ENTER}", "p, Enter"),
    5: ("z", "no entry starts with z"),
    6: ("{DOWN}", "Down"),
    7: ("{DOWN}{DOWN}", "Down twice"),
    8: ("{UP}", "Up (from nothing highlighted)"),
    9: ("{DOWN}{ENTER}", "Down, Enter"),
    10: ("{DOWN}{RIGHT}", "Down, Right"),
    11: ("{DOWN}{RIGHT}{LEFT}", "Down, Right, Left"),
    12: ("{RIGHT}", "Right with nothing highlighted"),
    13: ("bg", "b, then g in the submenu (one verb)"),
    14: ("ba", "b, then a in the submenu (two verbs)"),
    15: ("baa", "b, then a twice"),
    16: ("ba{ENTER}", "b, a, Enter"),
    17: ("b{ESC}", "b, Esc"),
    18: ("{ESC}", "Esc"),
    19: ("f", "f: the turf, one entry"),
    20: ("bb", "b twice"),
    21: ("B", "upper case B"),
    22: ("b{DOWN}{ENTER}", "b, Down, Enter"),
    # In the submenu of the first entry
    23: ("{DOWN}{RIGHT}g", "submenu: g (one verb)"),
    24: ("{DOWN}{RIGHT}a", "submenu: a (two verbs)"),
    25: ("{DOWN}{RIGHT}aa", "submenu: a twice"),
    26: ("{DOWN}{RIGHT}a{ENTER}", "submenu: a, Enter"),
    27: ("{DOWN}{RIGHT}{ENTER}", "submenu: Enter on the first verb"),
    28: ("{DOWN}{RIGHT}{DOWN}{ENTER}", "submenu: Down, Enter"),
    29: ("{DOWN}{RIGHT}{UP}", "submenu: Up from the first verb"),
    30: ("{DOWN}{RIGHT}{RIGHT}", "submenu: Right"),
    31: ("{DOWN}{RIGHT}{ESC}", "submenu: Esc"),
    32: ("{DOWN}{RIGHT}z", "submenu: no verb starts with z"),
    33: ("{DOWN}{DOWN}{DOWN}{DOWN}{DOWN}", "Down past the last entry"),
    34: ("{DOWN}{RIGHT}{DOWN}{DOWN}{DOWN}{DOWN}", "submenu: Down past the last verb"),
    35: ("{DOWN}{RIGHT}B", "submenu: upper case B"),
    36: ("w", "a movement key: the menu keeps it"),
    37: ("wb", "a movement key, then b"),
    38: ("t", "t: no entry; the game's T macro does not run"),
    39: ("{ESC}w", "Esc, then w: the game gets it again"),
    # The mouse on an entry (OD only: {HOVERm:i} keeps the cursor on entry i of menu m). Windows: the menu under the
    # mouse takes the keys (T31 again, 2026-12-06)
    40: ("{HOVER0:1}{HOVER1:3}g", "mouse on plum's Gamma: g runs Gamma"),
    41: ("{HOVER0:1}{HOVER1:3}a", "mouse on plum's Gamma: a highlights Alpha"),
    # The mouse on an entry whose verbs are open: letters go to the verbs (T31, the user's word of 2026-12-08)
    42: ("{HOVER0:1}b", "mouse on plum (its verbs open): b runs Beta"),
    43: ("{HOVER0:1}{HOVER1:0}{HOVER0:3}g", "mouse back from the verbs to floor: g runs floor's Gamma"),
    44: ("{HOVER0:1}aa", "mouse on plum: a twice highlights Another"),
    45: ("{HOVER0:1}aa{ENTER}", "mouse on plum: a, a, Enter runs Another"),
    46: ("{HOVER0:1}t", "mouse on plum: t, no verb; the game's T macro does not run"),
    47: ("{HOVER0:1}{DOWN}b", "mouse on plum, Down: the verbs close; b opens banana"),
}

HELD = {"{UP}": 38, "{DOWN}": 40, "{LEFT}": 37, "{RIGHT}": 39}


def odh(*args, check=True):
    r = subprocess.run([sys.executable, "-I", str(ODH), *map(str, args), "--scene"], capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    if check and r.returncode:
        raise RuntimeError(r.stdout[-500:] + r.stderr[-500:])
    return r.returncode == 0, (r.stdout if r.returncode == 0 else r.stdout + r.stderr)


def fail(why):
    """A BYOND run that could not press its keys records nothing true: exit 3, so no golden is written"""
    print(f"RECORDING FAILED: {why}", flush=True)
    sys.exit(3)


def events():
    try:
        return EVENTS.read_text("utf-8", "replace")
    except OSError:
        return ""


def wait_for(fn, timeout, step=0.05):
    t0 = time.time()
    while time.time() - t0 < timeout:
        v = fn()
        if v:
            return v
        time.sleep(step)
    return None


def calls(n):
    return [m.group(1) for m in re.finditer(rf"^{n} call=(.*)$", events(), re.M)]


def game_keys(n):
    return [m.group(1) for m in re.finditer(rf"^{n} key=(.*)$", events(), re.M)]


probe = Probe("odprobe") if ENGINE == "od" else None


def menus():
    if ENGINE == "od":
        got = probe.send("menus")["menus"]
    else:
        ok, out = odh("menus", "by", check=False)
        try:
            got = json.loads(out.strip().splitlines()[-1])
        except (ValueError, IndexError):
            fail(f"odh menus gave no answer: {out.strip()[-200:]}")
        got = sorted(got, key=lambda m: m["x"])
    return [{"items": m["items"], "hilite": m["hilite"]} for m in got]


def map_point():
    """BYOND: screen point of the tile east of the player (the map is the window's largest child, view 3)"""
    ok, tree = odh("tree", "by")
    client = re.search(r"client=(\d+)x(\d+)", tree)
    cw, ch = int(client.group(1)), int(client.group(2))
    best = None
    for m in re.finditer(r"pos=(-?\d+),(-?\d+) size=(\d+)x(\d+)", tree):
        x, y, w, h = map(int, m.groups())
        if w * h > cw * ch * 0.5 and (best is None or w * h > best[2] * best[3]):
            best = (x, y, w, h)
    if best is None:
        fail("no map control in the BYOND window tree")
    x, y, w, h = best
    tile = min(w, h) / 7
    return round(x + w / 2 + tile), round(y + h / 2)


def open_menu():
    if ENGINE == "od":
        s = probe.screen()
        m = probe.context(s["width"] / 2 + s["width"] / 7, s["height"] / 2)
        return bool(m.get("open"))
    ok, out = odh("focus", "by", check=False)
    try:
        if not json.loads(out.strip().splitlines()[-1]).get("foreground"):
            fail(f"BYOND is not the foreground window ({out.strip()[-200:]})")
    except (ValueError, IndexError):
        fail(f"odh focus gave no answer: {out.strip()[-200:]}")
    x, y = POINT
    ok, out = odh("click", "by", x, y, "--right", check=False)
    if not ok:
        fail(f"right click refused: {out.strip()[-300:]}")
    return wait_for(lambda: menus(), 3) is not None


def send(keys):
    for part in re.split(r"(\{(?:UP|DOWN|LEFT|RIGHT|HOVER\d:\d)\})", keys):
        if not part:
            continue
        if part.startswith("{HOVER"):
            if ENGINE != "od":
                fail("no hover steps on BYOND")
            level, index = map(int, part[6:-1].split(":"))
            # The menu lays out in the next frames (it moves from 0,0): ask until the mouse is on that entry twice in
            # a row, some frames apart
            t0, got, seen = time.time(), None, 0
            time.sleep(0.15)
            while time.time() - t0 < 3:
                want = (menus()[level:level + 1] or [{"items": []}])[0]["items"]
                try:
                    got = probe.send("menuhover", level, index).get("hovered")
                except ProbeError as e:
                    got = str(e)
                seen = seen + 1 if index < len(want) and got == want[index] else 0
                if seen == 2:
                    break
                time.sleep(0.1)
            else:
                sys.exit(f"menuhover {level} {index}: the mouse is on {got!r}")
            print(f"  hover {level}:{index} -> {json.dumps(menus())}", flush=True)
            continue
        if ENGINE == "od":
            try:
                probe.send("keys", part)
            except ProbeError as e:
                sys.exit(f"probe keys failed: {e}")
            continue
        if part in HELD:
            ok, out = odh("hold", "by", HELD[part], 40, "--no-activate", check=False)
        else:
            ok, out = odh("key", "by", part, "--no-activate", check=False)
        if not ok:
            fail(f"key {part!r} refused: {out.strip()[-300:]}")


def close_all():
    for _ in range(4):
        if not menus():
            return
        if ENGINE == "od":
            probe.send("context_close")
        else:
            send("{ESC}")
        time.sleep(0.2)
    if menus():
        fail("menus would not close")


t_all = time.time()
if not wait_for(lambda: re.search(r"^login$", events(), re.M), 20):
    sys.exit("scene not running: no login note in 20 s")
POINT = map_point() if ENGINE != "od" else None
for n in sorted(ONLY) if ONLY else list(STEPS):
    keys, what = STEPS[n]
    # Only a "N ready" written after go.txt counts (one left in the file must not start the keys early)
    start = len(events())
    (HERE / "go.tmp").write_text(str(n), "utf-8")
    (HERE / "go.tmp").replace(HERE / "go.txt")
    if not wait_for(lambda: re.search(rf"^{n} ready$", events()[start:], re.M), 5):
        sys.exit(f"step {n}: the scene did not take go.txt")
    if not open_menu():
        fail(f"step {n}: the menu did not open") if ENGINE != "od" else sys.exit(f"step {n}: the menu did not open")
    # BYOND: the native menu takes a moment to take keys and to act on them; OD acts in the frame
    time.sleep(0.3 if ENGINE != "od" else 0.05)
    send(keys)
    time.sleep(0.6 if ENGINE != "od" else 0.15)
    open_now = menus()
    wait_for(lambda: calls(n), 0.8 if ENGINE != "od" else 0.4)
    print(f"{n} menus={json.dumps(open_now)}", flush=True)
    print(f"{n} calls={json.dumps(calls(n))}", flush=True)
    print(f"{n} keys={json.dumps(game_keys(n))}", flush=True)
    if ENGINE == "od":
        probe.send("menuhover", "off")
    close_all()
    print(f"{n:2} {what:40} {keys!r:20} -> {json.dumps(open_now)} {calls(n)}", flush=True)
print(f"done in {time.time() - t_all:.0f}s")
