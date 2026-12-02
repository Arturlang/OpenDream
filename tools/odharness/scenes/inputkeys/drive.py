"""Drive the inputkeys scene on one engine and print each step's result. BYOND: real keys (needs focus). OD: keys
through the prompt hook "keys" action, where the window's own key events go (no focus, no real keyboard).

    python -I drive.py <od|by> [step ...]

Run the scene first; on OD with the prompt hook, which this uses to see popups and to close them fast. The scene
waits for steps.txt from this script and opens only those steps:
    odh.py scene inputkeys 500 400 --od-only --cvar opendream.test_prompt_dir=odprompt
Each step: wait for the popup "PN", send its keys, wait for "N result=". A popup still open after its keys is
closed (BYOND: click OK; OD: submit through the hook) and marked "stays open".
"""
import json, os, re, subprocess, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
ODH = HERE.parents[1] / "odh.py"
ENGINE = sys.argv[1]
ONLY = {int(x) for x in sys.argv[2:]}
EVENTS = HERE / f"events_{'od' if ENGINE == 'od' else 'byond'}.txt"
PROMPT_DIR = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / ("odprompt" if os.environ.get("ODH_SLOT", "0") == "0" else "odprompt_" + os.environ["ODH_SLOT"])

# step -> (keys in SendKeys syntax, what it checks)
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
}
# Steps where OD must show the selected item (prompt hook "selected_visible"); printed as "N visible=..."
VISIBLE_STEPS = {18, 19}


def odh(*args, check=True):
    r = subprocess.run([sys.executable, "-I", str(ODH), *map(str, args), "--scene"], capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    if check and r.returncode:
        raise RuntimeError(r.stdout[-500:] + r.stderr[-500:])
    return r.returncode == 0, r.stdout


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


def od_prompts():
    try:
        return json.loads((PROMPT_DIR / "prompts.json").read_text("utf-8")).get("prompts", [])
    except (OSError, ValueError):
        return []


def popup_open(title):
    if ENGINE == "od":
        return any(p.get("title") == title for p in od_prompts())
    ok, out = odh("windows", ENGINE, check=False)
    return ok and re.search(rf"'{title}'", out) is not None


def result(n):
    m = re.search(rf"^{n} result=(.*)$", events(), re.M)
    return m.group(1) if m else None


def buttons(title):
    """{label: (x, y)} of each button in a BYOND popup, from the Win32 tree"""
    ok, out = odh("tree", ENGINE, "--title", title, check=False)
    return {m.group(1): (int(m.group(2)) + int(m.group(4)) // 2, int(m.group(3)) + int(m.group(5)) // 2)
            for m in re.finditer(r"Button '([^']*)' pos=(\d+),(\d+) size=(\d+)x(\d+)", out)}


def close(title):
    for _ in range(3):
        if not popup_open(title):
            return
        if ENGINE == "od":
            for p in od_prompts():
                if p.get("title") == title:
                    PROMPT_DIR.joinpath("answer.txt").write_text(f"{p['id']}\tsubmit\n", "utf-8")
            wait_for(lambda: not popup_open(title), 2)
        else:
            b = buttons(title)
            if "OK" in b:
                odh("click", ENGINE, *b["OK"], "--title", title, check=False)
            else:
                odh("key", ENGINE, "{ENTER}", "--title", title, check=False)
            time.sleep(0.5)


ARROWS = {"{UP}": 38, "{DOWN}": 40, "{LEFT}": 37, "{RIGHT}": 39}


def send(keys, title):
    """SendKeys has no extended-key flag, so OD reads its arrows as numpad keys; arrows go through hold.
    False when the first call fails (the popup window is not there yet)."""
    first = True
    for part in re.split(r"(\{(?:UP|DOWN|LEFT|RIGHT)\})", keys):
        if not part:
            continue
        if part in ARROWS:
            ok, _ = odh("hold", ENGINE, ARROWS[part], 40, "--title", title, check=False)
        else:
            ok, _ = odh("key", ENGINE, part, "--title", title, check=False)
        if first and not ok:
            return False
        first = False
    return True


def send_when_open(keys, title):
    """The popup shows a moment after "N open". Send its keys once its window exists (the first key call fails
    while it does not), with a short wait for it to take the keyboard."""
    if ENGINE == "od":
        # OD: the keys go in through the prompt hook, where the window's own key events go. No real keyboard, so
        # no focus is needed, and no process per key
        p = wait_for(lambda: next((q for q in od_prompts() if q.get("title") == title), None), 5)
        if not p:
            return False
        if keys:
            PROMPT_DIR.joinpath("answer.txt").write_text(f"{p['id']}\tkeys\t{keys}\n", "utf-8")
            wait_for(lambda: not PROMPT_DIR.joinpath("answer.txt").exists(), 2, 0.02)
        return True
    t0 = time.time()
    while time.time() - t0 < 5:
        # With no keys there is no failing key call to tell; ask for the window (slow on BYOND, so only then)
        if (ENGINE == "od" or not keys) and not popup_open(title):
            time.sleep(0.05)
            continue
        time.sleep(0.25)
        if send(keys, title):
            return True
    return False


t_all = time.time()
steps = sorted(ONLY) if ONLY else list(STEPS)
steps_file = HERE / "steps.txt"
steps_file.write_text(" ".join(map(str, steps)), "utf-8")
# The scene deletes steps.txt when it takes it; an old events file says nothing about a running scene
if not wait_for(lambda: not steps_file.exists(), 10):
    steps_file.unlink(missing_ok=True)
    sys.exit("scene not running: it did not take steps.txt in 10 s (did it compile?)")
for n in steps:
    keys, what = STEPS[n]
    title = f"P{n}"
    if not wait_for(lambda: re.search(rf"^{n} open$", events(), re.M), 10):
        sys.exit(f"{n:2} {what:45} no popup in 10 s; stopping")
    labels = ""
    send_when_open(keys, title)
    if ENGINE == "od" and n in VISIBLE_STEPS:
        time.sleep(0.3)
        vis = [p.get("selected_visible") for p in od_prompts() if p.get("title") == title]
        print(f"{n} visible={vis[0] if vis else 'no prompt'}", flush=True)
    r = wait_for(lambda: result(n), 0.5)
    extra = ""
    if r is None:
        extra = " (stays open)"
        close(title)
        r = wait_for(lambda: result(n), 3)
    print(f"{n:2} {what:45} {('[' + labels + ']') if labels else '':18} {keys:16} -> {r}{extra}", flush=True)
print(f"done in {time.time() - t_all:.0f}s")
