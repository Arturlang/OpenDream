"""Drive the cmdbar scene on one engine: type into the command bar, print what it holds after and which verbs ran.
BYOND: real keys to the main window (it must be in front; the run stops with exit 3 when a key is refused, so no
golden is written from it). OD: keys through the probe "keys" command, to the control with the keyboard.

    python -I drive.py <od|by> [step ...]

Run the scene first (OD with the probe: --cvar opendream.test_probe_dir=odprobe, slot name from ODH_SLOT).
For each step the driver writes go.txt; the scene empties the bar, focuses it and notes "N ready"; the driver types
the keys, waits for the scene's notes to settle, and prints:
    N text=<json>      the bar's text at the end ("" if it never changed)
    N calls=<json>     the verbs that ran, with their arguments, in order
    N windows=<json>   BYOND only: other top-level windows of the client (a completion list, a "did you mean")
BYOND also saves a shot of the main window per step to shots_byond/N.png, to look at by eye.
After each step Esc goes to the client when a window other than the main one is open.
"""
import json, os, re, shutil, subprocess, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
ODH = HERE.parents[1] / "odh.py"
sys.path.insert(0, str(HERE.parents[1]))
from probe import Probe, ProbeError  # noqa: E402

ENGINE = sys.argv[1]
ONLY = {int(x) for x in sys.argv[2:]}
EVENTS = HERE / f"events_{'od' if ENGINE == 'od' else 'byond'}.txt"

# step -> (keys, what it checks). Keys are SendKeys syntax.
STEPS = {
    1: ("sa ", "unique prefix, Space"),
    2: ("te ", "prefix of two verbs (test one, test two), Space"),
    3: ("sa{TAB}", "unique prefix, Tab"),
    4: ("te{TAB}", "prefix of two verbs, Tab"),
    5: ("sa{ENTER}", "unique prefix, Enter: does sample run?"),
    6: ("te{ENTER}", "prefix of two verbs, Enter"),
    7: ("SA ", "prefix in upper case, Space"),
    8: ("Sa ", "prefix in mixed case, Space"),
    9: ("mi ", "prefix of set name \"Mixed Case Name\": shown as?"),
    10: ("mixed-case-name{ENTER}", "full name with hyphens, lower case, Enter"),
    11: ("MIXED-CASE-NAME{ENTER}", "full name in upper case, Enter"),
    12: ("un ", "proc under_score: shown as?"),
    13: ("under_score{ENTER}", "underscore form, Enter"),
    14: ("under-score{ENTER}", "hyphen form, Enter"),
    15: ("loo ", "prefix of look and lookup, Space"),
    16: ("look ", "look (also a prefix of lookup), Space"),
    17: ("look{ENTER}", "look, Enter"),
    18: ("poke b ", "mob argument: prefix of bob and bill, Space"),
    19: ("poke bo ", "mob argument: unique prefix, Space"),
    20: ("poke bo{TAB}", "mob argument: unique prefix, Tab"),
    21: ("poke bob{ENTER}", "mob argument, Enter"),
    22: ("poke bo{ENTER}", "mob argument prefix, Enter"),
    23: ("echo hello world{ENTER}", "text argument without quotes"),
    24: ("echo \"hello world\"{ENTER}", "text argument in quotes"),
    25: ("ec ", "prefix of a verb with a text argument, Space"),
    26: (".sa ", "leading dot, Space"),
    27: ("xyz ", "no verb starts so, Space"),
    28: ("xyz{ENTER}", "no verb starts so, Enter"),
    29: ("sample{ENTER}", "full name, Enter"),
    30: ("te {DOWN}{ENTER}", "prefix of two verbs, Space, Down, Enter"),
    31: ("te  ", "prefix of two verbs, Space twice"),
    32: ("t{TAB}{TAB}", "one letter, Tab twice"),
    # The completion list (the user's word, not recorded on BYOND: a popup window there)
    33: ("te {DOWN}{DOWN}{ENTER}", "list: Down twice, Enter picks the second"),
    34: ("te{TAB}{UP}{TAB}", "list after Tab: Up goes to the last, Tab picks"),
    35: ("te o", "list: typing narrows it"),
    36: ("te {ESC}", "list: Esc closes it, the text stays"),
    37: ("poke b i{DOWN}{ENTER}", "argument list: narrowed, Down, Enter picks"),
    38: ("te {CLICK1}", "list: a click on the second entry picks it"),
    39: ("ec{TAB}", "a verb with one match: no list"),
    # History (T45, the user's word, not recorded on BYOND)
    40: ("look{ENTER}{UP}", "history: Up shows the line entered last"),
    41: ("look{ENTER}sample{ENTER}{UP}{UP}", "history: Up twice"),
    42: ("look{ENTER}xy{UP}{DOWN}", "history: Up, Down gives back the line being typed"),
    43: ("look{ENTER}te {UP}", "history and list: with the list open Up moves in the list"),
    44: ("te {DOWN}{CLICK1}", "list: the first highlighted, a click on the second picks the second"),
}

# Arrow keys go through hold (SendKeys sends them without the extended-key flag)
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


def notes(n, since=0):
    """The scene's notes of step n, from character `since` of the events file on (the part this step wrote)"""
    return [m.group(1) for m in re.finditer(rf"^{n} (.*)$", events()[since:], re.M)]


def other_windows():
    if ENGINE == "od":
        return None
    ok, out = odh("windows", "by", check=False)
    found = [(m.group(1), int(m.group(2)), int(m.group(3))) for m in
             re.finditer(r"'(.*)' (\d+)x(\d+) at", out)]
    found.sort(key=lambda w: -w[1] * w[2])
    return [list(w) for w in found[1:]]


def byond_in_front():
    ok, out = odh("focus", "by", check=False)
    try:
        f = json.loads(out.strip().splitlines()[-1])
    except (ValueError, IndexError):
        fail(f"odh focus gave no answer: {out.strip()[-200:]}")
    if not f.get("foreground"):
        fail(f"BYOND is not the foreground window ({out.strip()[-200:]})")


probe = Probe("odprobe") if ENGINE == "od" else None


def send(keys):
    for part in re.split(r"(\{(?:UP|DOWN|LEFT|RIGHT|CLICK\d)\})", keys):
        if not part:
            continue
        if part.startswith("{CLICK"):
            # A left click on an entry of the completion list (OD: through the input manager as an OS button)
            if ENGINE != "od":
                fail("no list clicks on BYOND")
            row = int(part[6:-1])
            rows = probe.send("completion").get("rows_y") or []
            if row >= len(rows):
                sys.exit(f"no list row {row}: {rows}")
            probe.send("mouseat", "completion", 20, rows[row], "left")
            continue
        if ENGINE == "od":
            try:
                probe.send("keys", part)
            except ProbeError as e:
                sys.exit(f"probe keys failed: {e}")
            continue
        if part in HELD:
            ok, out = odh("hold", "by", HELD[part], 40, check=False)
        else:
            ok, out = odh("key", "by", part, check=False)
        if not ok:
            fail(f"key {part!r} refused: {out.strip()[-300:]}")


def settle(n, start, quiet=0.6, limit=4):
    """Wait until the scene notes nothing new for a while"""
    t0, last, since = time.time(), None, time.time()
    while time.time() - t0 < limit:
        cur = len(notes(n, start))
        if cur != last:
            last, since = cur, time.time()
        elif time.time() - since >= quiet:
            return
        time.sleep(0.05)


t_all = time.time()
if not wait_for(lambda: re.search(r"^login$", events(), re.M), 20):
    sys.exit("scene not running: no login note in 20 s")
shots = HERE / "shots_byond"
if ENGINE != "od":
    shutil.rmtree(shots, ignore_errors=True)
    shots.mkdir()
for n in sorted(ONLY) if ONLY else list(STEPS):
    keys, what = STEPS[n]
    # Only notes written after go.txt count: an "N ready" already in the file (a go.txt left by a stopped run, read
    # at login) let the keys go before the scene changed its step, and the verb was noted under the step before
    start = len(events())
    # Written whole and then renamed: the scene must not read a half-written file
    (HERE / "go.tmp").write_text(str(n), "utf-8")
    (HERE / "go.tmp").replace(HERE / "go.txt")
    if not wait_for(lambda: "ready" in notes(n, start), 5):
        sys.exit(f"step {n}: the scene did not take go.txt")
    time.sleep(0.2)
    if ENGINE != "od":
        byond_in_front()
    send(keys)
    settle(n, start)
    texts = [json.loads(x[5:]) for x in notes(n, start) if x.startswith("text=")]
    calls = [x[5:] for x in notes(n, start) if x.startswith("call=")]
    print(f"{n} text={json.dumps(texts[-1] if texts else '')}", flush=True)
    print(f"{n} calls={json.dumps(calls)}", flush=True)
    if ENGINE == "od":
        try:
            shown = probe.send("completion")
        except ProbeError as e:
            shown = {"items": [f"probe: {e}"]}
        print(f"{n} list={json.dumps([shown.get('items') or [], shown.get('hilite', -1)])}", flush=True)
    wins = other_windows()
    if wins is not None:
        print(f"{n} windows={json.dumps(wins)}", flush=True)
        ok, out = odh("shot", "cmdbartmp", "by", check=False)
        for src in (HERE.parents[1] / "out").glob("*cmdbartmp_by.png"):
            shutil.move(src, shots / f"{n}.png")
        if wins:
            send("{ESC}")
            time.sleep(0.3)
    print(f"{n:2} {what:50} {keys!r} -> {json.dumps(texts[-1] if texts else '')} {calls}", flush=True)
print(f"done in {time.time() - t_all:.0f}s")
