"""Drive the inputkeys scene on one engine and print each step's result. BYOND: real keys (needs focus). OD: keys
through the prompt hook "keys" action, where the window's own key events go (no focus, no real keyboard).

    python -I drive.py <od|by> [step ...]

Run the scene first; on OD with the prompt hook, which this uses to see popups and to close them fast. The scene
waits for steps.txt from this script and opens only those steps:
    odh.py scene inputkeys 500 400 --od-only --cvar opendream.test_prompt_dir=odprompt
Each step: wait for the popup "PN", do its actions, wait for "N result=". A popup still open after its actions is
closed (BYOND: click OK; OD: submit through the hook) and marked "stays open".

A step is actions split by "|":
    KEYS          keys to the popup (SendKeys syntax; BYOND brings the popup to the front first)
    fg:KEYS       keys to whatever has the focus now, nothing brought to the front
    focus         print "N focusK=<window>:<control> default=<button>" (K counts from 1), or "N focusK=main"
    layout        print "N layout={json}": window size and, on BYOND, each dialog control's place
    result        wait for "N result="
    wait:NAME     wait for "N NAME=..." from the scene and print it
    close:TITLE   close another popup
    pause         0.3 s for the windows to settle
"""
import json, os, re, subprocess, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
ODH = HERE.parents[1] / "odh.py"
ENGINE = sys.argv[1]
ONLY = {int(x) for x in sys.argv[2:]}
EVENTS = HERE / f"events_{'od' if ENGINE == 'od' else 'byond'}.txt"
PROMPT_DIR = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / ("odprompt" if os.environ.get("ODH_SLOT", "0") == "0" else "odprompt_" + os.environ["ODH_SLOT"])

# step -> (actions, what it checks). Steps 1-19 only press keys; 20 on also read the focus, the layout, and keys
# that move the focus (Tab, Shift+Tab, Space, Home/End, Page Up/Down).
STEPS = {
    1: ("{ENTER}", "text: Enter submits the default"),
    2: ("{ESC}", "text: Esc cancels"),
    3: ("xy{ENTER}", "text: typing replaces the selected default"),
    4: ("{ESC}", "text, no cancel: Esc"),
    5: ("{ENTER}", "num: Enter submits"),
    6: ("{ENTER}", "list: Enter submits the default item"),
    7: ("{DOWN}{ENTER}", "list: Down moves the selection"),
    8: ("c{ENTER}", "list: typing a letter selects an item"),
    9: ("bl{ENTER}", "list: typing more letters narrows (b then l)"),
    10: ("{ESC}", "list: Esc cancels"),
    11: ("{ESC}", "list, no cancel: Esc"),
    12: ("{ENTER}", "alert: Enter presses the first button"),
    13: ("{ESC}", "alert: Esc"),
    14: ("{RIGHT}{ENTER}", "alert: Right then Enter"),
    15: ("{ENTER}", "message: Enter"),
    16: ("^{ENTER}", "message: Ctrl+Enter"),
    17: ("{ESC}", "message: Esc"),
    18: ("", "long list: default item35 (no keys)"),
    19: ("item0", "long list: typing goes up to item01"),
    # text, cancel allowed
    20: ("layout|focus|{TAB}|focus|{ENTER}", "text: focus at open, Tab, Enter"),
    21: ("{TAB}{TAB}|focus|{ENTER}", "text: Tab Tab, Enter"),
    22: ("+{TAB}|focus|{ENTER}", "text: Shift+Tab, Enter"),
    23: ("{TAB}{TAB}{TAB}|focus|xy{ENTER}", "text: Tab round to the edit, typing"),
    24: ("{TAB}{TAB} ", "text: Tab Tab, Space"),
    25: ("{TAB} ", "text: Tab, Space"),
    26: ("^{ENTER}", "text: Ctrl+Enter"),
    # text, no cancel
    27: ("layout|focus|{TAB}|focus|{TAB}|focus|{ENTER}", "text, no cancel: Tab order"),
    # num
    28: ("layout|focus|7{ENTER}", "num: typing replaces the default"),
    29: ("{ESC}", "num: Esc"),
    30: ("{TAB}{TAB}|focus|{ENTER}", "num: Tab Tab, Enter"),
    31: ("-2.5{ENTER}", "num: minus and point"),
    # list, cancel allowed
    32: ("layout|focus|{TAB}|focus|{ENTER}", "list: focus at open, Tab, Enter"),
    33: ("{TAB}{TAB}|focus|{ENTER}", "list: Tab Tab, Enter"),
    34: ("+{TAB}|focus|{ENTER}", "list: Shift+Tab, Enter"),
    35: ("{UP}{UP}{UP}{ENTER}", "list: Up past the top"),
    36: ("{END}{ENTER}", "list: End"),
    37: ("{DOWN}{HOME}{ENTER}", "list: Home"),
    38: ("b{ENTER}", "list: letter of the selected item"),
    39: ("{TAB} ", "list: Tab, Space"),
    40: ("{DOWN}{DOWN}{DOWN}{DOWN}{DOWN}{ENTER}", "list: Down past the end"),
    # list, no cancel
    41: ("layout|focus|{TAB}|focus|{TAB}|focus|{ENTER}", "list, no cancel: Tab order"),
    # long list (item35 selected)
    42: ("layout|{PGUP}{ENTER}", "long list: Page Up"),
    43: ("{PGDN}{ENTER}", "long list: Page Down"),
    44: ("{HOME}{ENTER}", "long list: Home"),
    # alert One Two Three
    45: ("layout|focus|{TAB}|focus|{ENTER}", "alert: focus at open, Tab, Enter"),
    46: ("+{TAB}|focus|{ENTER}", "alert: Shift+Tab, Enter"),
    47: ("{RIGHT}{RIGHT}{RIGHT}|focus|{ENTER}", "alert: Right past the end"),
    48: ("{LEFT}|focus|{ENTER}", "alert: Left from the first"),
    49: ("{DOWN}{ENTER}", "alert: Down"),
    50: ("{UP}{ENTER}", "alert: Up"),
    51: (" ", "alert: Space"),
    52: ("{TAB} ", "alert: Tab, Space"),
    53: ("t", "alert: a letter"),
    54: ("layout|focus|{ESC}", "alert, one button: Esc"),
    # message
    55: ("layout|focus|{TAB}|focus|{ENTER}", "message: Tab, Enter"),
    56: ("+{TAB}|focus|{ENTER}", "message: Shift+Tab, Enter"),
    57: ("{TAB}{TAB}|focus|{ENTER}", "message: Tab Tab, Enter"),
    58: ("xy", "message: typing replaces the default"),
    # focus after the popup closes: arrow keys move the mob
    59: ("{ENTER}|result|pause|focus|fg:{UP}|wait:moved", "text closed: arrows move"),
    60: ("{ESC}|result|pause|focus|fg:{UP}|wait:moved", "list cancelled: arrows move"),
    61: ("{ENTER}|result|pause|focus|fg:{UP}|wait:moved", "alert closed: arrows move"),
    # two prompts: P62a opens first, P62 on top of it
    62: ("focus|fg:{ENTER}|pause|focus|fg:{ENTER}|pause|focus|close:P62a|wait:first", "two prompts: Enter twice"),
    # last: may open an error box on BYOND
    63: ("ab{ENTER}", "num: letters"),
}
# Steps where OD must show the selected item (prompt hook "selected_visible"); printed as "N visible=..."
VISIBLE_STEPS = {18, 19}


def odh(*args, check=True):
    r = subprocess.run([sys.executable, "-I", str(ODH), *map(str, args), "--scene"], capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    if check and r.returncode:
        raise RuntimeError(r.stdout[-500:] + r.stderr[-500:])
    return r.returncode == 0, (r.stdout if r.returncode == 0 else r.stdout + r.stderr)


# The last step may leave BYOND with an error box; the steps before it still count
RISKY = 63


class Stuck(Exception):
    pass


def fail(why):
    """A BYOND run that could not press its keys (session locked, another program in front) records nothing true:
    stop with exit code 3 so no golden is written from it"""
    print(f"RECORDING FAILED: {why}", flush=True)
    sys.exit(3)


def events():
    return EVENTS.read_text("utf-8", "replace") if EVENTS.exists() else ""


def wait_for(fn, timeout, step=0.05):
    t0 = time.time()
    while time.time() - t0 < timeout:
        v = fn()
        if v:
            return v
        time.sleep(step)
    return None


def od_state():
    try:
        return json.loads((PROMPT_DIR / "prompts.json").read_text("utf-8"))
    except (OSError, ValueError):
        return {}


def od_prompts():
    return od_state().get("prompts", [])


def popup_open(title):
    if ENGINE == "od":
        return any(p.get("title") == title for p in od_prompts())
    ok, out = odh("windows", ENGINE, check=False)
    return ok and re.search(rf"'{title}'", out) is not None


def scene_value(n, name):
    m = re.search(rf"^{n} {name}=(.*)$", events(), re.M)
    return m.group(1) if m else None


def result(n):
    return scene_value(n, "result")


def buttons(title):
    """{label: (x, y)} of each button in a BYOND popup, from the Win32 tree"""
    ok, out = odh("tree", ENGINE, "--title", title, check=False)
    return {m.group(1): (int(m.group(2)) + int(m.group(4)) // 2, int(m.group(3)) + int(m.group(5)) // 2)
            for m in re.finditer(r"Button '([^']*)' pos=(\d+),(\d+) size=(\d+)x(\d+)", out)}


def od_send(line):
    """One hook line; returns once the hook applied it and wrote the state after it"""
    before = od_state().get("serial")
    PROMPT_DIR.joinpath("answer.txt").write_text(line + "\n", "utf-8")
    wait_for(lambda: not PROMPT_DIR.joinpath("answer.txt").exists(), 2, 0.02)
    if before is None:
        time.sleep(0.1)
    else:
        wait_for(lambda: od_state().get("serial") != before, 1, 0.02)


def close(title):
    for _ in range(3):
        if not popup_open(title):
            return
        if ENGINE == "od":
            for p in od_prompts():
                if p.get("title") == title:
                    od_send(f"{p['id']}\tsubmit")
            wait_for(lambda: not popup_open(title), 2)
        else:
            b = buttons(title)
            if "OK" in b:
                odh("click", ENGINE, *b["OK"], "--title", title, check=False)
            else:
                odh("key", ENGINE, "{ENTER}", "--title", title, check=False)
            time.sleep(0.5)
    if ENGINE != "od" and popup_open(title):
        if title == f"P{RISKY}":
            raise Stuck()
        fail(f"could not close {title}")


# Keys that SendKeys sends without the extended-key flag (OD would read them as numpad keys): sent through hold
HELD = {"{UP}": 38, "{DOWN}": 40, "{LEFT}": 37, "{RIGHT}": 39, "{HOME}": 36, "{END}": 35, "{PGUP}": 33, "{PGDN}": 34}


def send(keys, title):
    """Real keys to a BYOND popup (title None: to the focused window, nothing brought to the front).
    The error text when the first call fails (the popup window is not there yet, or another program is in front),
    else None. A later key that fails stops the run."""
    where = ["--title", title] if title else ["--no-activate"]
    first = True
    for part in re.split(r"(\{(?:UP|DOWN|LEFT|RIGHT|HOME|END|PGUP|PGDN)\})", keys):
        if not part:
            continue
        if part in HELD:
            ok, out = odh("hold", ENGINE, HELD[part], 40, *where, check=False)
        else:
            ok, out = odh("key", ENGINE, part, *where, check=False)
        if not ok:
            if first:
                return out.strip()[-300:] or "key call failed"
            fail(f"key {part!r} to {title or 'the focused window'} refused: {out.strip()[-300:]}")
        first = False
    return None


def focus_name():
    """'<popup title>:<edit|list|button:Label|other> default=<button>', or 'main' when no popup has the focus"""
    if ENGINE == "od":
        return od_state().get("focus", "no focus field")
    ok, out = odh("focus", ENGINE, check=False)
    try:
        f = json.loads(out.strip().splitlines()[-1])
    except (ValueError, IndexError):
        return "unknown"
    if not f.get("foreground"):
        fail(f"BYOND is not the foreground window ({out.strip()[-200:]})")
    active = f.get("active") or ""
    if not re.fullmatch(r"P\d+a?", active):
        return "main"
    cls = f.get("class") or ""
    control = ("edit" if "edit" in cls.lower() else "list" if "listbox" in cls.lower() else
               f"button:{f.get('text')}" if cls == "Button" else cls.lower() or "none")
    return f"{active}:{control} default={f.get('default')}"


def layout(title):
    """Window size and the dialog's controls (BYOND: Win32 tree; OD: what the prompt hook tells)"""
    ok, out = odh("windows", ENGINE, check=False)
    m = re.search(rf"'{title}' (\d+)x(\d+)", out)
    d = {"window": [int(m.group(1)), int(m.group(2))] if m else None}
    if ENGINE == "od":
        p = next((q for q in od_prompts() if q.get("title") == title), {})
        d["client"], d["controls"] = p.get("client"), p.get("controls")
        return d
    ok, out = odh("tree", ENGINE, "--title", title, check=False)
    c = re.search(r"client=(\d+)x(\d+)", out)
    d["client"] = [int(c.group(1)), int(c.group(2))] if c else None
    d["controls"] = [[m.group(1), m.group(2), *map(int, m.group(3, 4, 5, 6)), m.group(7)] for m in re.finditer(
        r"^\s*(\S+) '([^']*)' pos=(-?\d+),(-?\d+) size=(\d+)x(\d+) style=(\S+)", out, re.M)]
    return d


def run_actions(n, actions, title):
    focus_count = 0
    fg_count = 0
    for act in actions.split("|"):
        if act == "":
            continue
        if act == "focus":
            focus_count += 1
            print(f"{n} focus{focus_count}={focus_name()}", flush=True)
            if ENGINE == "od":
                # Not compared: which OD window the OS has in front (None: another program is in front)
                print(f"{n} os{focus_count}={od_state().get('os_window')}", flush=True)
        elif act == "layout":
            print(f"{n} layout={json.dumps(layout(title))}", flush=True)
        elif act == "pause":
            time.sleep(0.3)
        elif act == "result":
            wait_for(lambda: result(n), 3)
        elif act.startswith("wait:"):
            name = act[5:]
            print(f"{n} {name}={wait_for(lambda: scene_value(n, name), 5)}", flush=True)
        elif act.startswith("close:"):
            close(act[6:])
        elif act.startswith("fg:"):
            fg_count += 1
            if ENGINE == "od":
                od_send(f"0\tkeys\t{act[3:]}")
            elif (err := send(act[3:], None)) is not None:
                fail(f"step {n}: keys to the focused window refused: {err}")
        elif ENGINE == "od":
            p = next((q for q in od_prompts() if q.get("title") == title), None)
            if p:
                od_send(f"{p['id']}\tkeys\t{act}")
        else:
            # The first key call fails while the popup window is not there yet
            t0 = time.time()
            while (err := send(act, title)) is not None:
                if time.time() - t0 > 5:
                    fail(f"step {n}: keys {act!r} to {title} refused: {err}")
                time.sleep(0.25)


def wait_open(title, need_window):
    """The popup shows a moment after "N open"; wait for it, and on BYOND a moment more for it to take the keyboard"""
    if ENGINE == "od":
        return wait_for(lambda: next((q for q in od_prompts() if q.get("title") == title), None), 5) is not None
    if not need_window:
        return True  # the first key call tells
    if not wait_for(lambda: popup_open(title), 5, 0.05):
        return False
    time.sleep(0.25)
    return True


t_all = time.time()
steps = sorted(ONLY) if ONLY else list(STEPS)
steps_file = HERE / "steps.txt"
steps_file.write_text(" ".join(map(str, steps)), "utf-8")
# The scene deletes steps.txt when it takes it; an old events file says nothing about a running scene
if not wait_for(lambda: not steps_file.exists(), 10):
    steps_file.unlink(missing_ok=True)
    sys.exit("scene not running: it did not take steps.txt in 10 s (did it compile?)")
for n in steps:
    actions, what = STEPS[n]
    title = f"P{n}"
    if not wait_for(lambda: re.search(rf"^{n} open$", events(), re.M), 10):
        sys.exit(f"{n:2} {what:45} no popup in 10 s; stopping")
    # Steps that start with something other than keys to the popup need its window first
    first = actions.split("|")[0]
    wait_open(title, need_window=first == "" or first in ("focus", "layout") or first.startswith("fg:"))
    run_actions(n, actions, title)
    if ENGINE == "od" and n in VISIBLE_STEPS:
        time.sleep(0.3)
        vis = [p.get("selected_visible") for p in od_prompts() if p.get("title") == title]
        print(f"{n} visible={vis[0] if vis else 'no prompt'}", flush=True)
    r = wait_for(lambda: result(n), 0.5)
    extra = ""
    if r is None:
        extra = " (stays open)"
        try:
            close(title)
        except Stuck:
            print(f"{n:2} {what:45} {actions:16} -> stuck (popup would not close)", flush=True)
            break
        r = wait_for(lambda: result(n), 3)
    if r is None and ENGINE != "od":
        fail(f"step {n}: no result")
    print(f"{n:2} {what:45} {actions:16} -> {r}{extra}", flush=True)
print(f"done in {time.time() - t_all:.0f}s")
