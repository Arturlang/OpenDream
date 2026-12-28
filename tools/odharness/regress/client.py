"""Client regression tests: map layout and mouse input on the OD client, with no real mouse and no window focus.

    python -I client.py [case ...] [--golden]

Cases run a scene (scenes/<name>) with odh.py. Layout cases find each solid-colour screen object in the OD
screenshot and compare its place, in tiles from the marker object, with golden/client_<case>.json (measured on
BYOND with --golden). Input cases drive the OD client through the test probe (probe.py) and read the server log.
"""
import hashlib, json, os, re, subprocess, sys, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = Path(__file__).resolve().parent
ODH = HERE.parent / "odh.py"
OUT = HERE.parent / "out"
SCENES = HERE.parent / "scenes"
OD_ROOT = Path(os.environ.get("OD_ROOT", HERE.parents[2]))  # as odh.OD; a shard runs from a copy of the harness
sys.path.insert(0, str(HERE.parent))
from probe import Probe, ProbeError, slot_name, state_file  # noqa: E402
import ports  # noqa: E402
import runcap  # noqa: E402

TOLERANCE = 0.1  # tiles


def scene_module(scene, name):
    """A helper module of a scene (scenes/<scene>/<name>.py), loaded by its path under its own module name: a bare
    `import measure` after a sys.path insert gave the module another scene had loaded first (HARNESS-11)."""
    import importlib.util
    key = f"scene_{scene}_{name}"
    if key not in sys.modules:
        spec = importlib.util.spec_from_file_location(key, SCENES / scene / f"{name}.py")
        mod = importlib.util.module_from_spec(spec)
        sys.modules[key] = mod
        spec.loader.exec_module(mod)
    return sys.modules[key]


# One OD client for all OD-only scenes (odh.py scene --reuse): each case gets the same cvars, so the client of the
# last case can join the next scene's server. A client start costs about 4 s a case.
SCENE_CVARS = ["--cvar", f"opendream.test_probe_dir={slot_name('odprobe')}",
               "--cvar", f"opendream.test_prompt_dir={slot_name('odprompt')}",
               # Engine light's shadow fill and feathering off: light cases compare exact pictures (lightfx turns them on)
               "--cvar", "opendream.light_shadow_fill=0", "--cvar", "opendream.light_feather=0",
               # Many scenes use SEE_TURFS to see the map without the sight shading (sightxray checks the default)
               "--cvar", "opendream.sight_through_show=1"]
# CACHE_VERIFY=1: kept sprite lists and kept sorts checked against ones made again; a difference is a client log
# warning (SPRITECACHE MISMATCH, KEPTSORT DIFFER)
if os.environ.get("CACHE_VERIFY"):
    SCENE_CVARS += ["--cvar", "opendream.sprite_cache_verify=true", "--cvar", "opendream.kept_sort_verify=true"]
# PLANE_VERIFY=1: each drawn frame with held planes (and skipped empty planes with filters) is drawn again in full and
# compared; a difference is a client log warning ("Plane hold changed the picture")
if os.environ.get("PLANE_VERIFY"):
    SCENE_CVARS += ["--cvar", "opendream.plane_hold_verify=true"]
# PARALLEL_COLLECT=1: the map's entities are looked at on worker threads (opendream.parallel_collect), and each
# worker's result is worked out again on the main thread and compared (opendream.parallel_collect_verify)
if os.environ.get("PARALLEL_COLLECT"):
    SCENE_CVARS += ["--cvar", "opendream.parallel_collect=true", "--cvar", "opendream.parallel_collect_verify=true"]

# STEP_ANIMATIONS=1 runs the cases with animate() in steps of 1/60 s
if os.environ.get("STEP_ANIMATIONS"):
    SCENE_CVARS += ["--cvar", "opendream.step_animations=true"]

# ATOM_TARGETS=1 draws each kept atom render target again and compares them; a difference is a client log warning ("Kept
# render target changed")
if os.environ.get("ATOM_TARGETS"):
    SCENE_CVARS += ["--cvar", "opendream.keep_atom_targets_verify=true"]

# KEPT_LIST=1 runs the cases with the kept sprite list on, verifying it every frame
if os.environ.get("KEPT_LIST"):
    SCENE_CVARS += ["--cvar", "opendream.kept_list=true", "--cvar", "opendream.kept_list_verify=true"]

# KEPT_LIGHT=1 compares the kept static lights to a full redraw every frame
if os.environ.get("KEPT_LIGHT"):
    SCENE_CVARS += ["--cvar", "opendream.light_keep=true", "--cvar", "opendream.light_keep_verify=true"]


def kept_list_result(case):
    """With KEPT_LIST=1, fails the case if any frame had a wrong kept list. Resets the counters."""
    try:
        p = Probe("odprobe", timeout=5)
        v = p.send("keptlist")
        p.send("keptlist", "reset")
    except ProbeError as e:
        print(f"  {case}: kept list check not read ({e})")
        return []
    print(f"  {case}: kept list: {v['verified']} frames checked ({v['verified_sprites']} sprites), {v['differ']} differ, "
          f"fallback {v['fallback']}")
    return [f"{case}: {v['differ']} kept list frames differ, last: {v['last']}"] if v["differ"] else []


def kept_light_result(case):
    """With KEPT_LIGHT=1, fails the case if any frame's kept lights were off by more than 1 of 255. Resets the counters."""
    try:
        p = Probe("odprobe", timeout=5)
        v = p.send("keptlight")
        p.send("keptlight", "reset")
    except ProbeError as e:
        print(f"  {case}: kept light check not read ({e})")
        return []
    print(f"  {case}: kept light: {v['verified']} frames checked, {v['differ']} differ, worst {v['worst']}, "
          f"fallback {v['fallback']}")
    return [f"{case}: {v['differ']} kept light frames differ, last: {v['last']}"] if v["differ"] else []


def parallel_verify_result(case):
    """PARALLEL_COLLECT=1: worker results compared with the main thread's in this case; counts start again"""
    try:
        p = Probe("odprobe", timeout=5)
        v = p.send("parallelcollect", "get")
        p.send("parallelcollect", "reset")
    except ProbeError as e:
        print(f"  {case}: parallel verify not read ({e})")
        return []
    print(f"  {case}: parallel verify: {v['workers']} looked at on workers, {v['verified']} compared, "
          f"{v['differ']} differ, kept lists found same {v['kept_same']}")
    return [f"{case}: {v['differ']} worker looks differ, last: {v['last']}"] if v["differ"] else []


def plane_verify_result(case):
    """PLANE_VERIFY=1: frames the scene client drew both ways in this case and those that differ"""
    try:
        p = Probe("odprobe", timeout=5)
        v = p.send("planehold", "get")
        p.send("planehold", "verify", "on")
    except ProbeError as e:
        print(f"  {case}: plane verify not read ({e})")
        return []
    print(f"  {case}: plane verify: frames {v['compared']} compared {v['differ']} differ, planes held {v['held']}")
    return [f"{case}: plane hold changed {v['differ']} frames, last: {v['last']}"] if v["differ"] else []


def cache_verify_result(case):
    """CACHE_VERIFY=1: the differences the scene client found in this case; the counts start again for the next"""
    try:
        p = Probe("odprobe", timeout=5)
        kept = p.send("spritecache", "verify", "get")
        sort = p.send("keptsort", "verify", "get")
        p.send("spritecache", "verify", "on")
        p.send("keptsort", "verify", "on")
    except ProbeError as e:
        print(f"  {case}: cache verify not read ({e})")
        return []
    print(f"  {case}: cache verify: lists {kept['compared']} compared {kept['mismatches']} differ, "
          f"sorts {sort['compared']} compared {sort['differ']} differ")
    fails = []
    if kept["mismatches"]:
        fails.append(f"{case}: {kept['mismatches']} kept sprite lists differ, last: {kept['last']}")
    if sort["differ"]:
        fails.append(f"{case}: {sort['differ']} kept sorts differ, last: {sort['last']}")
    return fails


# --timing: where each case's time goes (odh phases, sleeps by caller); see timing_line()
TIMES = {}
SUBTIMES = {}  # parts of the odh scene phases above (not added to the sum)
LINES = {}  # waits by the line of the case file they come from
_sleep = time.sleep


def _wait_line(f, s):
    while f and Path(f.f_code.co_filename).stem in ("probe", "subprocess"):
        f = f.f_back
    if f:
        key = f"{Path(f.f_code.co_filename).stem}:{f.f_lineno}"
        LINES[key] = LINES.get(key, 0) + s


def _timed_sleep(s):
    f = sys._getframe(1)
    mod = Path(f.f_code.co_filename).stem
    key = ("sleep fixed" if s >= 0.25 else "sleep poll") if mod == "client" else f"wait {mod}"
    if mod == "probe":
        SUBTIMES[f"probe {f.f_code.co_name}"] = SUBTIMES.get(f"probe {f.f_code.co_name}", 0) + s
    TIMES[key] = TIMES.get(key, 0) + s
    _wait_line(f, s)
    _sleep(s)


time.sleep = _timed_sleep


def timing_line(total):
    parts = {k: v for k, v in TIMES.items() if v >= 0.05}
    rest = total - sum(TIMES.values())
    sub = ", ".join(f"{k} {v:.1f}" for k, v in sorted(SUBTIMES.items()) if v >= 0.05)
    top = sorted(LINES.items(), key=lambda kv: -kv[1])[:12]
    lines = ", ".join(f"{k} {v:.1f}" for k, v in top if v >= 0.5)
    return "  time: " + ", ".join(f"{k} {v:.1f}" for k, v in sorted(parts.items())) + f", other {rest:.1f}" + \
        (f"\n  time parts: {sub}" if sub else "") + (f"\n  time lines: {lines}" if lines else "")


def odh(*args):
    args = [str(x) for x in args]
    if args[0] == "scene" and "--od-only" in args:
        drop = {i for i, x in enumerate(args) if x == "--cvar"} | {i + 1 for i, x in enumerate(args) if x == "--cvar"}
        args = [x for i, x in enumerate(args) if i not in drop and x != "--shot"] + SCENE_CVARS + ["--reuse"] + \
            ([] if "--shot" in args else ["--no-shot"])
    if RUN["prestart"] and args[0] in ("scene", "stop"):
        RUN["prestart"].wait(60)  # a scene-prestart still at work: let it write its state first
        RUN["prestart"] = None
    t0 = time.time()
    r = subprocess.run([sys.executable, "-I", str(ODH), *args], capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    wall = time.time() - t0
    m = re.search(r"^ODH-TIMING (.*)$", r.stdout, re.M)
    if m:
        phases = json.loads(m.group(1))
        for k, v in phases.items():
            d, key = (SUBTIMES, k[4:]) if k.startswith("sub_") else (TIMES, f"odh scene {k}")
            d[key] = d.get(key, 0) + v
        TIMES["odh scene python"] = TIMES.get("odh scene python", 0) + wall - sum(
            v for k, v in phases.items() if not k.startswith("sub_"))
    else:
        TIMES[f"odh {args[0]}"] = TIMES.get(f"odh {args[0]}", 0) + wall
    if r.returncode:
        raise RuntimeError(f"odh {' '.join(map(str, args))} failed:\n{r.stdout[-1500:]}{r.stderr[-1500:]}")
    for ln in re.findall(r"^client (?:replaced|started again): .*$|^memory: .*$|^  probe: slow .*$", r.stdout, re.M):
        print(ln)
    if args[0] == "scene":
        scene_started(args)
    return r.stdout


STATE = state_file(HERE.parent / "state.json")


def scene_state():
    return json.loads(STATE.read_text("utf-8"))


def server_log():
    """The log of the running (or last) scene server: it has two places (odh.py scene-prestart)"""
    return Path(scene_state().get("scene_od_server_log") or OUT / "scene_od_server.log")


# Next server ahead: the first scene each case starts is kept in out/scene_plan.json. When a case's first scene runs,
# the next case's server starts beside it (odh.py scene-prestart): it loads its json and runs no DM code until that
# case asks for it, so the scene starts as before, less the 0.8 s of a server start. Not while a SOLO case runs:
# those measure frames or times, and a server start takes CPU.
SOLO = {"tgwalk", "ghostedge","fpscap", "mobdraw", "holdframes", "movelag", "slowball", "animstart", "parallax", "planeswap", "relayswap", "parallelstart",
        "browsersc", "tguiload", "tguiloadslow", "soundcheck", "statusbubble", "newlookanim", "inputkeys", "animloop", "preloadslow",
        "floatlayers", "easing", "tgmacros", "playonce"}
PLAN_FILE = OUT / "scene_plan.json"
RUN = {"case": None, "next": None, "first": True, "prestart": None, "plan": {}, "new_plan": {}}


def scene_started(args):
    case = RUN["case"]
    if not case or not RUN["first"]:
        return
    RUN["first"] = False
    if "--od-only" in args:
        RUN["new_plan"][case] = args[1:]
    nxt = RUN["next"]
    want = RUN["plan"].get(nxt)
    if want and case not in SOLO and nxt not in FRESH_CLIENT:
        RUN["prestart"] = subprocess.Popen([sys.executable, "-I", str(ODH), "scene-prestart", *want],
                                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def boxes(png, palette):
    """{name: (left, top, right, bottom)} of each palette colour in the screenshot."""
    from PIL import Image
    im = Image.open(png).convert("RGB")
    w, h = im.size
    px = im.load()
    want = {tuple(int(c[i:i + 2], 16) for i in (1, 3, 5)): n for n, c in palette.items()}
    found = {}
    for y in range(h):
        for x in range(w):
            n = want.get(px[x, y])
            if n is None:
                continue
            b = found.get(n)
            found[n] = (x, y, x, y) if b is None else (min(b[0], x), min(b[1], y), max(b[2], x), max(b[3], y))
    return found


def tiles(found, marker="marker"):
    """Each box as (x, y, w, h) in tiles from the marker's top left. The marker is one tile."""
    m = found[marker]
    size = m[2] - m[0] + 1
    return {n: [round((b[0] - m[0]) / size, 2), round((b[1] - m[1]) / size, 2),
                round((b[2] - b[0] + 1) / size, 2), round((b[3] - b[1] + 1) / size, 2)] for n, b in found.items()}


# --- layout ------------------------------------------------------------------------------------------------

LAYOUT = {
    "screen_layout": {
        "marker": "#ff00ff", "b0": "#ff0000", "b1": "#00ff00", "b2": "#0000ff", "b3": "#ffff00", "b4": "#00ffff",
        "g0": "#800000", "g1": "#008000", "g2": "#000080", "g3": "#808000", "g4": "#008080", "g5": "#800080",
        "g6": "#ff8000", "g7": "#80ff00", "g8": "#0080ff", "g9": "#ff0080", "g10": "#8000ff", "g11": "#00ff80",
        "l0": "#c04000", "l1": "#40c000", "l2": "#0040c0",
    },
}


def run_layout(case, golden):
    palette = LAYOUT[case]
    golden_file = HERE / "golden" / f"client_{case}.json"
    if golden:
        odh("scene", case, 900, 700)
        by = tiles(boxes(OUT / f"scene_{case}_by.png", palette))
        golden_file.write_text(json.dumps(by, indent=1, sort_keys=True), "utf-8")
    else:
        odh("scene", case, 900, 700, "--od-only", "--wait", 2, "--shot")
    want = json.loads(golden_file.read_text("utf-8"))
    got = tiles(boxes(OUT / f"scene_{case}_od.png", palette))
    fails = []
    for name, w in sorted(want.items()):
        g = got.get(name)
        if g is None:
            fails.append(f"{case}: {name} not drawn")
        elif any(abs(a - b) > TOLERANCE for a, b in zip(g, w)):
            fails.append(f"{case}: {name} at {g}, BYOND {w} (tiles x, y, w, h from marker)")
    return fails


def run_rscreuse(case, golden):
    """The client joins a second server whose resource ids name other files (zoomnormal's tiles.dmi, then
    screen_layout's). Icon files sent ahead and decoded on a worker were kept by id over the reconnect: the old
    tiles.dmi had none of the new states, so screen_layout's boxes were not drawn and visxy's took no clicks."""
    odh("scene", "zoomnormal", 400, 400, "--od-only", "--wait", 1)
    fails = run_layout("screen_layout", False)
    return [f"{case}: after zoomnormal on the same client: {f}" for f in fails]


# --- input -------------------------------------------------------------------------------------------------

def run_maptext_hover(case, golden):
    """An opaque screen icon with maptext: every point of the icon picks it, and a hover with no click before it
    calls MouseEntered(). Broke on OD: the mouse map used the maptext texture (TGMC lobby buttons hovered only on
    their letters), and a map sent no hover before its first click."""
    p = Probe("odprobe")
    odh("scene", "maptext_hover", 900, 700, "--od-only", "--wait", 1, "--cvar", p.cvar)
    log = server_log()
    fails = []
    try:
        s = p.wait_ready()
        icons = [x for x in p.find(s, icon_state="button") if not x["maptext"] and x["w"]]
        if not icons:
            return [f"{case}: button sprite not found in the probe screen dump"]
        b = icons[0]
        for fx, fy in [(0.5, 0.5), (0.15, 0.15), (0.85, 0.15), (0.15, 0.85), (0.85, 0.85)]:
            x, y = b["x"] + fx * b["w"], b["y"] + fy * b["h"]
            r = p.pick(x, y)
            if r.get("name") != "button":
                fails.append(f"{case}: pick at {fx},{fy} of the icon gave {r.get('name') or r.get('atom')}")
        before = log.read_text("utf-8", "replace").count("MouseEntered")
        p.hover(b["x"] + b["w"] / 2, b["y"] + b["h"] / 2)
        deadline = time.time() + 3
        while time.time() < deadline and log.read_text("utf-8", "replace").count("MouseEntered") == before:
            time.sleep(0.1)
        if log.read_text("utf-8", "replace").count("MouseEntered") == before:
            fails.append(f"{case}: no MouseEntered() after a hover (no click before it)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_tgmacros(case, golden):
    """TGMC makes its Any and Any+UP macros with winset at runtime. OD read the winset name "Any+UP" as "Any UP",
    did not register it, and sent no key release: TGMC kept every key held and the mob stopped moving. Keys go in
    through the probe (the input manager), not as real keys: the case runs with the window in the background."""
    events = HERE.parent / "scenes" / case / "events_od.txt"
    log = OUT / "scene_od_client.log"
    log_from = log.stat().st_size if log.exists() else 0  # the reused client's log holds the scenes before
    events.unlink(missing_ok=True)
    odh("scene", case, 640, 480, "--od-only", "--wait", 0)

    def wait_text(line, timeout):
        end = time.time() + timeout
        while True:
            got = events.read_text("utf-8", "replace") if events.exists() else ""
            if line in got or time.time() >= end:
                return got
            time.sleep(0.05)

    if "macros now" not in wait_text("macros now", 10):
        return [f"{case}: the scene did not set its macros"]
    # D down and up through the input manager, as OS key events (the probe; no real key, so the window stays in
    # the background: a real key press brought it to the front, and the user's next click took the keys from it)
    p = Probe("odprobe")
    try:
        p.send("keycombo", "D")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    text = wait_text("up D", 3)
    fails = []
    if "down D" not in text:
        fails.append(f"{case}: no KeyDown for D")
    if "up D held=[]" not in text:
        fails.append(f"{case}: no KeyUp for D (key stays held)")
    with open(log, "rb") as f:
        f.seek(log_from)
        client_log = f.read().decode("utf-8", "replace")
    fails += [f"{case}: {ln.strip()[:150]}" for ln in client_log.splitlines() if "Invalid keybind" in ln]

    # MISC-35: W held, then the main window loses the OS focus (alt-tab). BYOND sends the key-up macros; OD sent
    # none, so TGMC walked on. The focus event is the probe's (the real OS focus does not change).
    try:
        p.send("keydown", "W")
        if "down W" not in wait_text("down W", 3):
            fails.append(f"{case}: MISC-35: no KeyDown for W held")
        else:
            p.send("window_focus", "false")
            if "up W held=[]" not in wait_text("up W", 3):
                fails.append(f"{case}: MISC-35: window lost focus with W held: no KeyUp for W")
        p.send("window_focus", "true")
        p.send("keyup", "W")
    except ProbeError as e:
        fails.append(f"{case}: MISC-35: probe: {e}")

    # T69: TGMC's Tab macro ".winset "input.focus=true?map.focus=true:input.focus=true"" moves the keyboard from the
    # map to the input bar and back. OD read the ":" of the ternary as a ":type" control id (so no else), and the
    # bar took Tab for completion, so the macro did not run while it had the keyboard. The focus read is the client's
    # own keyboard focus; the window is never brought to the front, so no OS focus change moves it.
    try:
        got = []
        for _ in range(3):
            p.send("keycombo", "Tab")
            got.append(p.focus().get("focus"))
        if got != ["mainwindow.input", None, "mainwindow.input"]:
            fails.append(f"{case}: T69: focus after Tab, Tab, Tab: {got}, want the input bar, the map, the input bar")
    except ProbeError as e:
        fails.append(f"{case}: T69: probe: {e}")
    return fails


def run_tabchat(case, golden):
    """TG-46: /tg/'s Tab macro ".output output_browser.browseroutput:update <verbs/focus>" and ".winset
    "output_browser.browseroutput.focus=true?map.focus=true:output_browser.browseroutput.focus=true"" gives the chat
    bar (an <input> in the tgui panel) the keyboard; Tab in the bar gives it back to the map (the page's
    winset map.focus=true). OD's winget of a browser's focus gave the last winset value, so after the first round
    the browser still said true and each next Tab went to the map. Keys go in through the probe."""
    events = HERE.parent / "scenes" / case / "events_od.txt"
    p = Probe("odprobe")
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def text():
        return events.read_text("utf-8", "replace") if events.exists() else ""

    def wait_for(cond, timeout=3):
        end = time.time() + timeout
        while not (got := cond()) and time.time() < end:
            time.sleep(0.05)
        return got

    fails = []
    try:
        p.wait_ready()
        if not wait_for(lambda: "page loaded" in text() and "macros" in text(), 10):
            return [f"{case}: the page or the macros did not load: {text()[-300:]}"]

        def page():
            return p.js_eval("output_browser.browseroutput", "(document.activeElement||{}).id+'|'+document.getElementById('cb').value")

        def focus():
            return p.winget("map", "focus"), p.winget("output_browser.browseroutput", "focus")

        for n in range(1, 3):
            # The macro's ".output ...:update" focuses the bar in the page; the winset gives the browser the keys
            p.send("keycombo", "Tab")
            got = wait_for(lambda: focus() == ("false", "true") and page().startswith("cb|") and focus())
            if not got:
                fails.append(f"{case}: Tab {2 * n - 1} (map to chat): map, browser focus {focus()}, page {page()!r}")
                break
            p.keys("hi")
            if not wait_for(lambda: page() == f"cb|{'hi' * n}"):
                fails.append(f"{case}: typed text after Tab {2 * n - 1}: page (focus|text) {page()!r}")
            # Tab in the bar: the page does winset map.focus=true
            p.send("keycombo", "Tab")
            if not wait_for(lambda: focus() == ("true", "false")):
                fails.append(f"{case}: Tab {2 * n} (chat to map): map, browser focus {focus()}, want true, false")
                break
            p.keys("w")
            if not wait_for(lambda: "down W" in text()):
                fails.append(f"{case}: W after Tab {2 * n} did not reach the map's macros")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_loginmob(case, golden):
    """The mob made for a new player takes the key as its name before Login(), over the type's name (BYOND).
    A mob made by the game keeps its name. OD kept the type's name."""
    events = HERE.parent / "scenes" / case / "events_od.txt"
    odh("scene", case, 400, 300, "--od-only", "--wait", 2)
    deadline = time.time() + 5
    text = ""
    while time.time() < deadline and "game-made" not in text:
        text = events.read_text("utf-8", "replace") if events.exists() else ""
        time.sleep(0.1)
    fails = []
    if "Login: name=key" not in text:
        fails.append(f"{case}: login mob not named after the key: {text.strip()[:200]}")
    if "game-made mob: name=Bob" not in text:
        fails.append(f"{case}: a mob made by the game was renamed")
    return fails


def run_verbusage(case, golden):
    """TG-44: world.tick_usage as a verb and Click() read it on an idle 20 fps server. BYOND 516 read 10-50 (the
    place in the tick where the command came). OD ran input just before the next tick and read the time since the
    last tick's start: 94-139. /tg/ queues a map click at 95 or more and a Topic at 85 or more to the next MC run (a
    tick; up to seconds while the MC fails). Want under 50. The scene starts twice: the second time the client joins
    again, and its map must be centred as on a first join (the client kept the old entity systems after a reconnect)."""
    events = HERE.parent / "scenes" / case / "events_od.txt"
    p = Probe("odprobe", timeout=10)
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def lines():
        return events.read_text("utf-8", "replace").splitlines() if events.exists() else []

    def ask(action, kind, tries=5):
        """Run the action until a new line of that kind comes (input sent before the client knows its verbs is lost)"""
        n = sum(x.startswith(kind) for x in lines())
        for _ in range(tries):
            action()
            deadline = time.time() + 1
            while time.time() < deadline:
                if sum(x.startswith(kind) for x in lines()) > n:
                    return
                time.sleep(0.02)
        raise RuntimeError(f"{case}: no {kind} line: {lines()}")

    p.wait_ready()
    # A client that joins again (the harness reuses scene clients) must centre the 7x7 map like a new one: the old
    # client kept the entity systems of its first connection and found no grid, so the eye sat on the mob at 1,1
    # and the map moved 3 tiles up and right (clicks at fixed pixels then hit nothing). The middle is turf 4,4.
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    # Probe points are map pixels (7 tiles of 32), whatever the window's size and letterbox
    cx, cy, tile = 112, 112, 32
    mid = p.pick(cx, cy).get("atom")
    if mid != "turf:4,4,1":
        return [f"{case}: after a reconnect the map middle is {mid}, want turf:4,4,1 (map not centred)"]
    for dx, dy in ((-1, 0), (1, 0), (0, -1), (0, 1)):
        ask(lambda: p.mouse(cx + dx * tile, cy + dy * tile), "click")
    deadline = time.time() + 5
    while time.time() < deadline and sum(x.startswith("verb") for x in lines()) < 6:
        time.sleep(0.05)
    got = [x for x in lines() if x != "login"]
    if sum(x.startswith("verb") for x in got) < 6:
        return [f"{case}: want 6 verb lines from Login, got {got}"]
    print(f"  {case}: {' | '.join(got)}")
    bad = [x for x in got if int(x.split()[1]) >= 50]
    return [f"{case}: tick_usage 50 or more in player input: {bad} (all: {got})"] if bad else []


def run_viewsight(case, golden):
    """view()/oview()/range() with a client center, usr as the default center, client.eye on an obj (both
    perspectives) and mob.sight (PARITY-6). Lines must equal golden/client_viewsight.txt (BYOND 516, from
    `odh.py scene viewsight --by-only --by-port N`; the player's name made MOB). OD threw "Invalid argument" for
    a client center and ignored sight."""
    if golden:
        return [f"{case}: golden is made by hand (see the docstring)"]
    events = HERE.parent / "scenes" / case / "events_od.txt"
    events.unlink(missing_ok=True)
    odh("scene", case, 400, 300, "--od-only", "--wait", 0)
    deadline = time.time() + 10
    text = ""
    while time.time() < deadline and "done" not in text:
        text = events.read_text("utf-8", "replace") if events.exists() else ""
        time.sleep(0.1)
    lines = text.splitlines()
    first = next((x for x in lines if "view(3)=" in x), "")
    name = first.split("T5:5,", 1)[1] if "T5:5," in first else None
    got = [x.replace(name, "MOB") if name else x for x in lines]
    want = (HERE / "golden" / "client_viewsight.txt").read_text("utf-8").splitlines()
    if got == want:
        return []
    bad = [f"  BYOND: {w}\n  OD:    {g}" for w, g in zip(want, got) if w != g]
    if len(got) != len(want):
        bad.append(f"  {len(got)} lines, want {len(want)}")
    return [f"{case}: {len(bad)} lines differ\n" + "\n".join(bad[:6])]


def run_inputkeys(case, golden):
    """Keys in input() and alert() popups: Enter, Esc, arrows, typed letters (scenes/inputkeys/drive.py), compared
    with what BYOND returned (golden/client_inputkeys.json). OD had no Esc, no arrows and no typing in lists, no
    keys at all in alerts, and Enter did nothing in a message box. Steps 20-63 add Tab order, Space, Home/End/Page
    keys, the focused control, the focus after close, two prompts, and window size and button places. On OD the
    keys go in through the prompt hook (no focus needed; about 37 s for 63 steps)."""
    drive = HERE.parent / "scenes" / case / "drive.py"
    (HERE.parent / "scenes" / case / "steps.txt").unlink(missing_ok=True)

    def parse(out):
        """{"N": result, "N focus1": ..., "N moved": ..., "N layout": {...}} from the driver's output"""
        got = {m.group(1): m.group(2) for m in re.finditer(r"^\s*(\d+) .* -> (.*?)\s*$", out, re.M)}
        for m in re.finditer(r"^(\d+) (focus\d+|moved|first|fg\d+|layout)=(.*?)\s*$", out, re.M):
            got[f"{m.group(1)} {m.group(2)}"] = json.loads(m.group(3)) if m.group(2) == "layout" else m.group(3)
        return got

    if golden:
        odh("scene", case, 500, 400, "--by-only", "--wait", 1)
        r = subprocess.run([sys.executable, "-I", str(drive), "by"], capture_output=True, text=True, encoding="utf-8")
        odh("stop", "scene")
        print(r.stdout[-3000:] + r.stderr[-1500:])
        got = parse(r.stdout)
        # A run that could not press its keys must never replace good data
        if r.returncode or "done in" not in r.stdout or not all(str(n) in got for n in range(1, 63)):
            return [f"{case}: BYOND recording failed (exit {r.returncode}); golden NOT written"]
        (HERE / "golden" / f"client_{case}.json").write_text(json.dumps(got, indent=1), "utf-8")
    want = json.loads((HERE / "golden" / f"client_{case}.json").read_text("utf-8"))
    odh("scene", case, 500, 400, "--od-only", "--wait", 1, "--cvar", f"opendream.test_prompt_dir={slot_name('odprompt')}")
    r = subprocess.run([sys.executable, "-I", str(drive), "od"], capture_output=True, text=True, encoding="utf-8")
    lines = {m.group(1): m.group(0).strip() for m in re.finditer(r"^\s*(\d+) .* -> (.*?)\s*$", r.stdout, re.M)}
    got = parse(r.stdout)
    # Known differences from BYOND (golden/client_inputkeys_od_differs.json): what OD must keep doing there
    assumed = json.loads((HERE / "golden" / f"client_{case}_od_differs.json").read_text("utf-8"))
    fails = []
    for n, w in {**want, **assumed}.items():
        source = "known OD difference" if n in assumed else "BYOND"
        if n.endswith(" layout"):
            # Outer window size within 6 px: OD draws its own frame and fonts, so a few pixels differ
            g = (got.get(n) or {}).get("window")
            if not g or not w.get("window") or any(abs(a - b) > 6 for a, b in zip(g, w["window"])):
                fails.append(f"{case}: step {n}: window {g} ({source} {w.get('window')})")
            # Buttons: same labels in the same order, each within 4 px (both are inside-window pixels)
            want_b = [c for c in w.get("controls") or [] if c[0] == "Button"]
            got_b = [c for c in (got.get(n) or {}).get("controls") or [] if c[0] == "Button"]
            if want_b and [c[1].replace("&", "") for c in want_b] != [c[1] for c in got_b]:
                fails.append(f"{case}: step {n}: buttons {[c[1] for c in got_b]} ({source} {[c[1] for c in want_b]})")
            elif want_b and any(abs(a - b) > 4 for wc, gc in zip(want_b, got_b) for a, b in zip(wc[2:6], gc[2:6])):
                fails.append(f"{case}: step {n}: button places {[c[2:6] for c in got_b]} ({source} {[c[2:6] for c in want_b]})")
        elif got.get(n) != w:
            fails.append(f"{case}: {lines.get(n, n + ' ' + str(got.get(n)))} ({source} {w})")
    lacking = sorted((k for k in got if k not in want and k not in assumed), key=lambda k: (int(k.split()[0]), k))
    if lacking:
        print(f"  {case}: not checked, no BYOND golden yet: {', '.join(lacking)}")
    # A long list keeps its selected item in view (it scrolled out of view before)
    for n, vis in re.findall(r"^(\d+) visible=(.*)$", r.stdout, re.M):
        if vis.strip() != "True":
            fails.append(f"{case}: step {n} selected list item not in view ({vis.strip()})")
    if not got:
        fails.append(f"{case}: driver gave no results: {(r.stdout + r.stderr)[-300:]}")
    return fails


def run_mousedown(case, golden):
    """client/MouseDown, MouseUp, MouseDrag, MouseDrop and Click with BYOND's order and control id. TGMC guns fire
    from client/MouseDown() (control must be the map) until MouseUp(), and aim with MouseDrag(). OD sent no
    press, release or drag at all, and Click() had no control. Driven through the probe (press/hover/release)."""
    p = Probe("odprobe")
    events = HERE.parent / "scenes" / case / "events_od.txt"
    odh("scene", case, 600, 600, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []
    try:
        s = p.wait_ready()
        w, h = s["width"], s["height"]
        tile = w / 9  # view 4: 9 tiles across
        center, right = (w / 2, h / 2), (w / 2 + 2 * tile, h / 2)  # tiles 5,5 and 7,5

        def log_after(action):
            before = events.read_text("utf-8", "replace") if events.exists() else ""
            action()
            time.sleep(0.6)
            return (events.read_text("utf-8", "replace") if events.exists() else "")[len(before):]

        def steps(*actions):
            # One probe command per frame and server tick, as real input comes
            for act in actions:
                act()
                time.sleep(0.15)

        click = log_after(lambda: steps(lambda: p.press(*center), lambda: p.release(*center)))
        want_click = ["MouseDown object=5,5 loc=5,5 control=mainwindow.map left=1", "MouseUp object=5,5 control=mainwindow.map",
                      "Click object=5,5 loc=5,5 control=mainwindow.map"]
        if [ln for ln in click.splitlines() if ln] != want_click:
            fails.append(f"{case}: click gave {click.splitlines()}, BYOND {want_click}")

        drag = log_after(lambda: steps(lambda: p.press(*center), lambda: p.hover(*right), lambda: p.release(*right)))
        lines = [ln for ln in drag.splitlines() if ln]
        order = [ln.split(" ")[0] for ln in lines]
        if not (order[:1] == ["MouseDown"] and "MouseDrag" in order and order[-2:] == ["MouseUp", "MouseDrop"]):
            fails.append(f"{case}: drag gave {order}, BYOND MouseDown, MouseDrag..., MouseUp, MouseDrop")
        want_drag = "MouseDrag src=5,5 over=7,5 src_control=mainwindow.map over_control=mainwindow.map left=1"
        if want_drag not in lines:
            fails.append(f"{case}: no '{want_drag}' in {lines}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


class UnrelScene:
    """scenes/unrel through the probe: floor turfs with MouseMove, /atom MouseEntered/Exited, client mouse procs, one
    log line per call. a, b: row 8 ends (b = view pixel 272,48); box: the obj at 5,3; tile(x, y): a tile's centre."""

    def __init__(self, p):
        self.p = p
        self.events = SCENES / "unrel" / "events_od.txt"

    def start(self):
        odh("scene", "unrel", 600, 600, "--od-only", "--wait", 1, "--cvar", self.p.cvar)
        s = self.p.wait_ready()
        self.w, self.h = s["width"], s["height"]
        self.t = self.w / 9
        self.a, self.b = (self.t * 0.5, self.t * 1.5), (self.w - self.t * 0.5, self.t * 1.5)
        self.box = (self.t * 4.5, self.h - self.t * 2.5)
        return self.wait_for(lambda: "ready" in self.text(), 10)

    def tile(self, x, y):
        return (self.t * (x - 0.5), self.h - self.t * (y - 0.5))

    def text(self):
        return self.events.read_text("utf-8", "replace") if self.events.exists() else ""

    def wait_for(self, pred, timeout):
        deadline = time.time() + timeout
        while time.time() < deadline:
            if pred():
                return True
            time.sleep(0.02)
        return False


def run_dragmove(case, golden):
    """PERF-50: no MouseMove() while a mouse button is held. DM reference, MouseMove: "called when the mouse moves
    over the object with no buttons pressed". OD sent MouseMove beside MouseDrag all through a drag (~84/s)."""
    p = Probe("odprobe")
    u = UnrelScene(p)
    try:
        if not u.start():
            return [f"{case}: scene not ready"]
        start = len(u.text())
        p.press(*u.tile(1, 8))
        p.send("wiggle", *u.a, *u.b, 31)
        time.sleep(0.5)
        p.release(*u.b)
        if not u.wait_for(lambda: "MouseDrop" in u.text()[start:], 5):
            return [f"{case}: no MouseDrop() in 5 s"]
        lines = u.text()[start:].splitlines()
        fails = []
        if not any(ln.startswith("MouseDrag") for ln in lines):
            fails.append(f"{case}: no MouseDrag() in the drag: {lines[:5]}")
        moves = [ln for ln in lines if ln.startswith("MouseMove")]
        if moves:
            fails.append(f"{case}: {len(moves)} MouseMove() with the button held, first {moves[0]}")
        return fails
    except ProbeError as e:
        return [f"{case}: probe: {e}"]


def run_moverate(case, golden):
    """PERF-50: MouseMove() and MouseDrag() at most once a server tick while the mouse moves every frame inside one
    atom (the client merges moves, newest wins), still at least every other tick, at world.fps 20 and 40. OD sent
    one per client frame (~86/s at 120 fps) on the one reliable channel, and a press after them waited behind lost
    ones. No BYOND reference: DreamSeeker ignores posted mouse moves for hover (tgmouse/README.md)."""
    p = Probe("odprobe")
    u = UnrelScene(p)
    fails = []

    def rate(kind, run, secs=1.5):
        start = len(u.text())
        t0 = time.time()
        run()
        time.sleep(secs)
        p.send("wiggle", 0, 0, 0, 0, 0)
        took = time.time() - t0
        time.sleep(0.3)
        return sum(1 for ln in u.text()[start:].splitlines() if ln.startswith(kind)) / took

    try:
        if not u.start():
            return [f"{case}: scene not ready"]
        x, y = u.tile(3, 8)
        inside = ((x - 12, y - 4), (x + 12, y + 4))  # inside turf 3,8: no enter or exit
        for fps in (20, 40):
            if fps != 20:
                p.command(f"setfps {fps}")
                if not u.wait_for(lambda: f"fps {fps}" in u.text(), 5):
                    fails.append(f"{case}: setfps {fps} did not run")
                    break
                time.sleep(0.3)
            move = rate("MouseMove", lambda: p.send("wiggle", *inside[0], *inside[1], 100000))
            p.press(*u.tile(1, 8))
            drag = rate("MouseDrag", lambda: p.send("wiggle", *inside[0], *inside[1], 100000))
            p.release(x, y)
            for kind, got in (("MouseMove", move), ("MouseDrag", drag)):
                print(f"  {case}: world.fps {fps}: {kind} {got:.1f}/s")
                if got > fps * 1.15 + 1.5 or got < fps * 0.5:
                    fails.append(f"{case}: world.fps {fps}: {kind} {got:.1f}/s, want {fps * 0.5:.0f} to {fps} a second")
        p.command("setfps 20")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_lossorder(case, golden):
    """PERF-50: mouse event order on a lossy link (client 10 % loss, 50 ms lag). Each round: mouse moves over the
    floor every frame (MouseMove, MouseEntered/Exited), then a press and release on an obj in the next frame. No
    MouseMove() may run after the MouseDown() of a later press, and MouseEntered/MouseExited must pair up in order.
    The engine's redundant predictive events (unreliable, repeated) broke both: moves ran up to seconds after the
    click. Also the last move before each press must be the last place the mouse was (moves merged on the client
    must be sent before the press). Scene: scenes/unrel (shared with the PERF-50 tools)."""
    p = Probe("odprobe")
    u = UnrelScene(p)
    fails = []
    try:
        if not u.start():
            return [f"{case}: scene not ready"]
        a, b, box = u.a, u.b, u.box
        p.set_cvar("net.fakelagmin", 0.05)
        p.set_cvar("net.fakeloss", 0.1)
        for r in range(8):
            start = len(u.text())
            # 31 frames: the last move is at b, view pixel 272,48 = screen-loc 9:17,8:17
            p.send("wiggle", *a, *b, 31, *box)
            p.release(*box)
            if not u.wait_for(lambda: "Click 5,3" in u.text()[start:], 5):
                fails.append(f"{case}: round {r}: no Click() in 5 s")
                break
            time.sleep(0.6)  # more than a resend at 50 ms lag: a late move shows up here
            lines = u.text()[start:].splitlines()
            down = lines.index("MouseDown 5,3") if "MouseDown 5,3" in lines else len(lines)
            late = [ln for ln in lines[down:] if ln.startswith(("MouseMove", "MouseEntered", "MouseExited"))]
            if late:
                fails.append(f"{case}: round {r}: {len(late)} mouse events ran after the MouseDown() sent after them: {late[:3]}")
            moves = [ln for ln in lines[:down] if ln.startswith("MouseMove")]
            if not moves or not moves[-1].endswith(" 9:17,8:17"):
                fails.append(f"{case}: round {r}: last move before the press {moves[-1:]}, want one at 9:17,8:17")
        p.set_cvar("net.fakeloss", 0)
        p.set_cvar("net.fakelagmin", 0)
        inside = None
        for ln in u.text().splitlines():
            kind, _, rest = ln.partition(" ")
            if kind == "MouseEntered":
                if inside is not None:
                    fails.append(f"{case}: MouseEntered {rest} while still in {inside}")
                    break
                inside = rest
            elif kind == "MouseExited":
                if inside != rest:
                    fails.append(f"{case}: MouseExited {rest}, but the mouse was in {inside}")
                    break
                inside = None
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_mouseflags(case, golden):
    """MISC-56: objs that look the same, one type with MouseEntered()/MouseDown() (scenes/mouseflags). The server
    deduped appearances without their mouse event flags, so the obj with procs got the plain obj's appearance and
    the client sent no events for it: at start, and after a run-time change to the plain obj's look (verb fade)."""
    p = Probe("odprobe")
    events = HERE.parent / "scenes" / case / "events_od.txt"
    odh("scene", case, 600, 600, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []

    def text():
        return events.read_text("utf-8", "replace") if events.exists() else ""

    def wait_line(line, timeout=3):
        deadline = time.time() + timeout
        while time.time() < deadline and line not in text().splitlines():
            time.sleep(0.05)
        return line in text().splitlines()

    try:
        s = p.wait_ready()
        if not wait_line("ready", 10):
            return [f"{case}: scene not ready"]
        boxes_ = sorted(p.find(s, icon_state="box"), key=lambda b: (b["y"], b["x"]))
        if len(boxes_) != 4:
            return [f"{case}: {len(boxes_)} box sprites, want 4"]
        mid = [(b["x"] + b["w"] / 2, b["y"] + b["h"] / 2) for b in boxes_]
        plain_a, hover_a, plain_b, hover_b = mid  # top row 3,5 and 7,5; bottom row 3,3 and 7,3

        p.hover(*plain_a)
        time.sleep(0.15)
        p.hover(*hover_a)
        if not wait_line("MouseEntered 7,5"):
            fails.append(f"{case}: no MouseEntered() on the obj with mouse procs (same look as a plain obj)")
        p.press(*hover_a)
        time.sleep(0.15)
        p.release(*hover_a)
        if not wait_line("MouseDown 7,5"):
            fails.append(f"{case}: no MouseDown() on the obj with mouse procs (same look as a plain obj)")

        p.hover(*plain_b)
        p.command("fade")
        if not wait_line("faded"):
            return fails + [f"{case}: verb fade did not run"]
        time.sleep(0.3)
        p.hover(*hover_b)
        if not wait_line("MouseEntered 7,3"):
            fails.append(f"{case}: no MouseEntered() after a run-time look change to that of a plain obj")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_visxy(case, golden):
    """Click params icon-x/y and vis-x/y against BYOND (golden/client_visxy.json, scenes/visxy). BYOND maps icon-x/y
    back through the transform and sends vis-x/y (from the drawn box's corner) when they differ. OD sent no vis-x and
    an icon-x with no transform: /tg/'s kinesis took the turf 2 tiles west of the mouse on a 19x15 view (TG-19)."""
    return run_click_golden(case, ["points", "kinesis"], lambda p: (p.command("kinesis"), time.sleep(0.3)))


def run_opaquekt(case, golden):
    """A KEEP_TOGETHER screen object with mouse_opacity 2 takes clicks on its group's box only (scenes/opaquekt,
    golden/client_opaquekt.json from BYOND). OD's mouse map filled the whole group texture (128 px margin round it):
    /tg/'s C-20r in a backpack took clicks over 12 x 12 tiles (TG-33)."""
    return run_click_golden(case, ["points"])


def run_click_golden(case, parts, between=None):
    """Click each point of golden/client_<case>.json (1-based view pixels from the bottom-left) through the probe and
    compare the Click() line ("name params") the scene writes to events_od.txt; between(probe) runs after each part."""
    want = json.loads((HERE / "golden" / f"client_{case}.json").read_text("utf-8"))
    p = Probe("odprobe")
    events = SCENES / case / "events_od.txt"
    odh("scene", case, 640, 520, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []
    try:
        h = p.wait_ready()["height"]

        def click(px, py):
            before = events.read_text("utf-8", "replace") if events.exists() else ""
            x, y = px - 0.5, h - py + 0.5
            p.press(x, y)
            p.release(x, y)
            for _ in range(40):
                now = events.read_text("utf-8", "replace") if events.exists() else ""
                if len(now) > len(before):
                    return now[len(before):].strip().removeprefix("click ")
                time.sleep(0.05)
            return None

        for part in parts:
            for px, py, line in want[part]:
                got = click(px, py)
                same = got == line
                if got is not None and line is not None:
                    gname, _, gparams = got.partition(" ")
                    wname, _, wparams = line.partition(" ")
                    same = gname == wname and sorted(gparams.split(";")) == sorted(wparams.split(";"))
                if not same:
                    fails.append(f"{case}: at {px},{py} got '{got}', BYOND '{line}'")
            if between:
                between(p)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_xenohud(case, golden):
    """/tg/'s xenobio console HUD maptext (scenes/xenohud: Spess Font 6pt, line-height 1.4 outside, 1.9 and
    text-align center inside, two lines, bottom of the box). The white text rows in each blue box, px from its top,
    against BYOND 516's shot (out/scene26300_xenohud_by.png, measured): with the inner 1.9 OD drew the text 3 px lower,
    so the counts sat under the monkey and slime rows of tg's icon (TG-30)."""
    from PIL import Image
    want = {0: [(8, 13), (19, 24)], 1: [(8, 13), (19, 24)], 2: [(14, 19), (22, 27)], 3: [(19, 24)]}
    odh("scene", case, 700, 600, "--od-only", "--wait", 1, "--shot")
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    px = im.load()
    w, h = im.size
    blue = (0x30, 0x60, 0xa0)
    lefts = []
    for y in range(h):
        row = [x for x in range(w - 1) if px[x, y] == blue and px[x + 1, y] == blue and (x == 0 or px[x - 1, y] != blue)]
        if len(row) >= 4:
            lefts = [(x, y) for x in row[:4]]
            break
    if not lefts:
        return [f"{case}: no blue boxes in the shot"]
    fails = []
    for i, (x0, y0) in enumerate(lefts):
        runs, start = [], None
        for dy in range(-2, 34):
            lit = any(min(px[x, y0 + dy]) > 200 for x in range(x0, x0 + 32))
            if lit and start is None:
                start = dy
            elif not lit and start is not None:
                runs.append((start, dy - 1))
                start = None
        if runs != want[i]:
            fails.append(f"{case}: box {i} text rows {runs}, BYOND {want[i]}")
    return fails


def run_floatlayers(case, golden):
    """Overlays on float layers draw in layer order, not list order (scenes/floatlayers, same order as BYOND's
    screenshot). With the body overlay last in the list and a FLOAT_LAYER overlay beside it, OD drew the body over
    the gloves: TGMC field commanders spawned with bare hands and feet."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        s = p.wait_ready()
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    order = [x["icon_state"] for x in s["sprites"] if x["icon_state"] in ("base", "body", "uniform", "gloves", "float1")]
    want = ["base", "body", "uniform", "gloves", "float1"]
    return [] if order == want else [f"{case}: draw order {order}, BYOND {want}"]


def run_sidebounds(case, golden):
    """SIDE_MAP: where bounds overlap, layer decides, not the row (scenes/sidebounds). OD drew TGMC's tram
    subfloor (one object, bounds over the whole tram) over the floor tiles on it, and ignored compile-time bounds."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        s = p.wait_ready()
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    order = [x["name"] for x in s["sprites"] if x["name"] in ("platA", "platB", "platC", "floorA", "floorB", "floorC")]
    fails = []
    for plat, top in (("platA", "floorA"), ("platB", "floorB"), ("platC", "floorC")):
        if plat not in order or top not in order:
            fails.append(f"{case}: {plat} or {top} not drawn: {order}")
        elif order.index(plat) > order.index(top):
            fails.append(f"{case}: {plat} drawn over {top} (draw order {order}; layer, sort row "
                         f"{[(x['name'], x['layer'], x.get('sort_row')) for x in s['sprites'] if x['name'] in order]})")
    return fails


def run_sideoverlap(case, golden):
    """TG-31 (/tg/: an item put at a table's edge goes under the next table), TG-35 (the firelock on the south tile
    of a 2-tile door is drawn over the door). BYOND 516 (scenes/sideoverlap/byond.png): in SIDE_MAP pixel_y is a
    place (pixel_z is not), and where two places overlap, layer decides. OD sorted by the tile row only, and a
    place of 2 rows in its north row. Each pair: the first is drawn before the second."""
    p = Probe("odprobe")
    odh("scene", case, 304, 330, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        s = p.wait_ready()
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    order = [x["name"] for x in s["sprites"]]
    pairs = [("table 1,2", "item 1,3"), ("table 1,3", "item 1,3"), ("itemz 2,3", "table 2,2"),
             ("table 3,3", "item 3,2"), ("table 4,2", "item 4,3"), ("table 5,2", "item 4,3"),
             ("table 5,3", "item 4,3"), ("fire 7,2", "door 7,2"), ("fire 7,3", "door 7,2"),
             ("fire 9,2", "door 9,2"), ("fire 9,3", "door 9,2"), ("fire 1,6", "door 1,6"), ("fire 2,6", "door 1,6"),
             ("fire 7,6", "table 7,7"), ("fire 8,6", "table 8,7"), ("mount 9,6", "mob 9,6")]
    fails = []
    for first, second in pairs:
        if first not in order or second not in order:
            fails.append(f"{first} or {second} not drawn")
        elif order.index(first) > order.index(second):
            fails.append(f"{second} under {first}")
    return [f"{case}: {len(fails)} of {len(pairs)} pairs in the wrong order (BYOND: none): {fails}"] if fails else []


def run_spancrowd(case, golden):
    """TG-40 (/tg/: the SIDE_MAP spanning-sprite pass of TG-31 was 28-31% of the client main thread). scenes/spancrowd:
    105 items at pixel_y -6 (places over two rows), mobs and 96x96 icons, no place rule broken. Work of the pass per
    drawn frame from the probe status: sprites scanned (place_rows) and pairs compared (place_pairs). Old: each item
    scanned the sprites of 5 rows of the view and compared every pair in the columns of all that overlap it."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 500, 500, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        p.wait_ready()
        a = p.send("status")
        p.framewatch(30)
        b = p.send("status")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = max(1, b["frames_rendered"] - a["frames_rendered"])
    per = {k: (b.get(k, 0) - a.get(k, 0)) / frames for k in ("place_spans", "place_reorders", "place_rows", "place_pairs")}
    print(f"  {case}: per drawn frame ({frames}): " + ", ".join(f"{k} {v:.1f}" for k, v in per.items()))
    fails = []
    if per["place_spans"] < 100:
        fails.append(f"{case}: {per['place_spans']:.0f} spanning sprites a frame, want the 105 items")
    if per["place_reorders"] > 0:
        fails.append(f"{case}: {per['place_reorders']:.1f} reorders a frame, want 0 (no rule is broken)")
    if per["place_rows"] > PLACE_ROWS_MAX:
        fails.append(f"{case}: {per['place_rows']:.0f} sprites scanned a frame, want {PLACE_ROWS_MAX} or less")
    if per["place_pairs"] > PLACE_PAIRS_MAX:
        fails.append(f"{case}: {per['place_pairs']:.0f} pairs compared a frame, want {PLACE_PAIRS_MAX} or less")
    return fails


# Old (main ccda5740): about 7900 scanned and 5600 compared a frame
PLACE_ROWS_MAX, PLACE_PAIRS_MAX = 2000, 1000


def cover_check(p, label, want_culled):
    """TG-43 cover cull: sprites left out a drawn frame, and frames drawn both ways (verify) with 0 pixels apart"""
    p.set_cvar("opendream.cover_cull", "true")
    p.send("chunkbake", "off")  # The turf sprites are the cull's candidates (DEV-51 draws them from images)
    p.send("cover", "verify", "on")
    p.framewatch(8)
    v = p.send("cover", "verify", "get")
    p.send("cover", "verify", "off")
    p.send("chunkbake", "default")
    print(f"  {label}: cover cull {v['last_culled']} of {v['last_candidates']} sprites left out; frames compared "
          f"{v['compared']}, differ {v['differ']} ({v['differ_pixels']} px)")
    fails = []
    if v["differ"]:
        fails.append(f"{label}: cover cull changed {v['differ']} of {v['compared']} frames (last: {v['last']})")
    if v["last_culled"] != want_culled:
        fails.append(f"{label}: cover cull left out {v['last_culled']} sprites, want {want_culled}")
    if want_culled and v["compared"] < 3:
        fails.append(f"{label}: {v['compared']} frames compared with the cull, want 3 or more")
    return fails


def run_zcover(case, golden):
    """TG-43 cover cull on scenes/zholes -D BLUR: the plate of the level below blurs (size 1, a spread of 4 px), so the
    turfs below the hole's neighbours touch the hole's pixels and must be drawn; only the 2 turfs below under the
    crate and the vent (covered on the plate itself, before the blur) are left out. Verify: 0 pixels apart."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "zholes", 400, 400, "--od-only", "--wait", 0, "-D", "BLUR", "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.framewatch(5)
        return cover_check(p, case, 2)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]


def run_planehold(case, golden):
    """PERF-16 plane hold and empty planes with filters, on scenes/zholes -D EMPTYFX: the vent below animates, so
    the planes it is on (and the plates that read them) are drawn again while the floors keep their images; five
    empty plane masters with a filter each: outline, drop shadow, blur and a colour matrix make nothing from nothing
    and are skipped, the colour matrix with a constant row ("tint", plane 38) fills the view and is drawn. Verify:
    each drawn frame is drawn again in full with neither cut and compared (0 pixels apart)."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "zholes", 400, 400, "--od-only", "--wait", 0, "-D", "EMPTYFX", "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        p.set_cvar("opendream.plane_hold", "true")
        p.set_cvar("opendream.plane_hold_verify", "false")  # PLANE_VERIFY=1 sets it; the probe turns it on below
        p.send("emptyfx", "on")
        p.send("planestats", "on")
        p.framewatch(5)
        # The planes of a frame drawn without the verify's second, reference draw
        planes = {int(s.split(":")[0]): s for s in p.send("planestats", "get")["planes"]}
        p.send("planestats", "off")
        p.send("planehold", "verify", "on")
        p.framewatch(30)
        v = p.send("planehold", "get")
        p.send("planehold", "verify", "off")
        # opendream.multiz_ring off (measurement option): only the 9 turfs under the open turfs are drawn below, not
        # the 16 the holder objs show
        p.set_cvar("opendream.multiz_ring", "false")
        p.framewatch(3)
        a = p.send("status")
        p.framewatch(10)
        b = p.send("status")
        p.set_cvar("opendream.multiz_ring", "true")
        built = max(1, b["frames_rendered"] - a["frames_rendered"] + b["frames_held"] - a["frames_held"])
        ring_off = (b["vis_turfs"] - a["vis_turfs"]) / built
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    if abs(ring_off - 9) > 0.01:
        fails.append(f"{case}: multiz_ring off: {ring_off:.2f} turfs below drawn a frame, want 9")
    print(f"  {case}: frames compared {v['compared']}, differ {v['differ']} ({v['differ_pixels']} px); planes held "
          f"{v['held']}, drawn {v['drawn']}; fx planes: " + " ".join(planes.get(i, f"{i}:none")[:14] for i in range(34, 39)))
    if v["differ"]:
        fails.append(f"{case}: {v['differ']} of {v['compared']} frames differ with held planes (last: {v['last']})")
    if v["compared"] < 10:
        fails.append(f"{case}: {v['compared']} frames compared, want 10 or more")
    if v["held"] < v["compared"]:
        fails.append(f"{case}: {v['held']} planes held in {v['compared']} frames, want one or more a frame")
    for i in range(34, 38):
        if ":skip:" not in planes.get(i, ""):
            fails.append(f"{case}: empty plane {i} with a filter drawn: {planes.get(i)}")
    if ":skip:" in planes.get(38, ":skip:"):
        fails.append(f"{case}: plane 38 (colour matrix with a constant row) skipped: {planes.get(38)}")
    return fails


def run_zholes(case, golden):
    """TG-43 (/tg/: multi-z holes dip the FPS): scenes/zholes, a 3x3 hole that shows the level below as tg does (turfs
    in vis_contents of the open turfs and of holder objs around them, offset planes relayed through a filtered plate,
    a render target obj on a plane with no master). Counts per drawn frame (framewatch) from the probe status, and
    the hole's pixels. Old: the plane of the render target obj was freed and made again each frame (a full size
    render target: /tg/ 1-2 a drawn frame); the lists of what is on each turf below were made new each frame.
    The scene runs twice on one client: a kept turf list counted its below-turfs from a stale start (the counter's
    total since the client started), so the count grew by orders of magnitude from run to run."""
    fails, runs = [], []
    for run in range(2):
        p = Probe("odprobe", timeout=20)
        odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
        try:
            p.wait_ready()
            p.set_cvar("opendream.perf_display", 0)  # Over the map in the shot
            p.framewatch(10)  # Planes and pools settle
            a = p.send("status")
            p.framewatch(30)
            b = p.send("status")
            kept = p.send("spritecache")
            if run == 1:
                fails += cover_check(p, case, 18)
        except ProbeError as e:
            return fails + [f"{case}: probe: {e}"]
        frames = max(1, b["frames_rendered"] - a["frames_rendered"])
        per = {k: (b.get(k, 0) - a.get(k, 0)) / frames
               for k in ("planes_made", "vis_turfs", "vis_turf_lists_made", "sprites_drawn")}
        # A held frame (the same picture, not drawn again) has made its sprite list too
        built = frames + b["frames_held"] - a["frames_held"]
        per["vis_turfs"] = (b["vis_turfs"] - a["vis_turfs"]) / built
        sizes = {k: kept.get(k) for k in ("kept_lists", "kept_turf_lists", "kept_items", "kept_spare", "kept_vis_turfs")}
        runs.append(sizes)
        print(f"  {case} run {run + 1}: per drawn frame ({frames}): " + ", ".join(f"{k} {v:.2f}" for k, v in per.items())
              + "; " + ", ".join(f"{k} {v}" for k, v in sizes.items()))
        # 9 hole turfs and their 16 neighbours below
        if abs(per["vis_turfs"] - 25) > 0.01:
            fails.append(f"{case} run {run + 1}: {per['vis_turfs']:.2f} turfs below drawn a frame, want 25")
        if per["planes_made"] > 0.1:
            fails.append(f"{case}: {per['planes_made']:.2f} planes (full size render targets) made a frame, want 0")
        if per["vis_turf_lists_made"] > 0.1:
            fails.append(f"{case}: {per['vis_turf_lists_made']:.2f} lists of turf contents made a frame, want 0")
    # The kept lists of a new connection are those of the first: none carried over or grown
    if runs[1] != runs[0]:
        fails.append(f"{case}: kept lists after the second run {runs[1]}, after the first {runs[0]}")

    odh("shot", case, "od", "--scene")
    # The level below through the plate's 0.8 colour filter; the ring of turfs below the hole's neighbours lies
    # under the floor above (BYOND: scenes/zholes/by.png). The map is scaled (400x400 window): about 0.2 tile slack.
    found = boxes(OUT / f"scene_{case}_od.png", {"marker": "#E0E0E0", "below": "#9A3333", "crate": "#339A33"})
    if "marker" not in found:
        return fails + [f"{case}: no player on the shot; found {found}"]
    got = tiles(found)
    want = {"below": [3.0, -1.0, 3.0, 3.0], "crate": [4.0, 0.0, 1.0, 1.0]}
    for name, box in want.items():
        if name not in got or any(abs(g - w) > 0.3 for g, w in zip(got[name], box)):
            fails.append(f"{case}: {name} at {got.get(name)} tiles from the player, want {box}")
    return fails


def run_reconnect(case, golden):
    """A client that leaves a server and joins a new one (a server restart; here odh.py scene --reuse) loads the new
    skin and draws the map. OD kept the old main window id: the skin load threw (key "Window 1") and the map
    never drew again; it kept the old server's resources by id, so no icon loaded (black map, no clicks). Goes
    from scenes/floatlayers (cards.dmi) to scenes/visturf (tiles.dmi) and picks the player."""
    odh("scene", "floatlayers", 400, 400, "--od-only", "--wait", 0)
    try:
        odh("scene", "visturf", 400, 400, "--od-only", "--wait", 0)
        p = Probe("odprobe")
        s = p.wait_ready(10)
        mob = next((x for x in s["sprites"] if x["icon_state"] == "mob"), None)
        if mob is None:
            return [f"{case}: no player sprite after the reconnect"]
        got = p.pick(mob["x"] + mob["w"] / 2, mob["y"] + mob["h"] / 2)
    except (RuntimeError, ProbeError) as e:
        return [f"{case}: second connect: {str(e)[-300:]}"]
    return [] if got.get("atom") else [f"{case}: pick on the player after the reconnect gave {got}"]


def run_ktturn(case, golden):
    """A KEEP_TOGETHER object with a 90 degree transform (a lying TGMC human) is clicked where it is drawn
    (scenes/ktturn). The mouse map turned the group's texture about its own centre, not about the main icon, so
    lying humans could not be clicked. Picks along the turned bar must find it, and across it must not."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        p.wait_ready()
        fails = []
        # Tile centres in view pixels (224 x 224, top-left origin): turned (2,4), plain (6,4)
        for name, cx, along, across in (("turned", 48, (8, 0), (0, 10)), ("plain", 176, (0, 8), (10, 0))):
            for dx, dy in ((0, 0), along, (-along[0], -along[1])):
                got = p.pick(cx + dx, 112 + dy).get("name")
                if got != name:
                    fails.append(f"{case}: pick at {name} {dx:+},{dy:+} gave {got}")
            got = p.pick(cx + across[0], 112 + across[1]).get("name")
            if got == name:
                fails.append(f"{case}: pick across the bar of {name} still gave it (not turned in the mouse map?)")
        return fails
    except ProbeError as e:
        return [f"{case}: probe: {e}"]


def run_contextmenu(case, golden):
    """The right-click menu as BYOND shows it (scenes/contextmenu; rules measured on TGMC with the tour). OD sorted
    verbs by name only, offered an /atom/movable verb on turfs and an "in oview()" verb on usr, listed nameless
    atoms, put the mob's entry anywhere, and offered a verb whose argument is "as anything" (TGMC's Imaginary
    Friend) on every atom."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        s = p.wait_ready()
        cx, cy = s["width"] / 2, s["height"] / 2
        fails = []

        def menu(dx, label, items, verbs_of):
            m = p.context(cx + 32 * dx, cy)
            if m.get("items") != items:
                fails.append(f"{case}: {label}: entries {m.get('items')}, BYOND {items}")
            for name, want in verbs_of.items():
                if name in (m.get("items") or []):
                    got = p.context_item(m["items"].index(name)).get("verbs")
                    if got != want:
                        fails.append(f"{case}: {label}: verbs of {name} {got}, BYOND {want}")
            p.context_close()

        # Category order: none, "Admin", "Admin.Fun", "Debug"
        menu(1, "crate tile", ["crate", "floor"], {
            "crate": ["Beta No Category", "Movable Only", "Not On Me", "Alpha Fun", "Zeta Debug"],
            "floor": ["Beta No Category", "Alpha Fun", "Zeta Debug"]})
        # Own tile: the player (named after its key) then the floor; "in oview()" is not offered on usr
        m = p.context(cx, cy)
        items = m.get("items") or []
        if len(items) != 2 or items[1] != "floor":
            fails.append(f"{case}: own tile: entries {items}, BYOND [<player>, 'floor']")
        else:
            got = p.context_item(0).get("verbs")
            want = ["Beta No Category", "Give Thing", "Movable Only", "Alpha Fun", "Zeta Debug"]
            if got != want:
                fails.append(f"{case}: own tile: verbs of the player {got}, BYOND {want}")
        p.context_close()

        # T68: an atom is listed only where it takes clicks. The lamp's 5-tile light underlay is on a plane the mouse
        # does not see; the coin is moved 4 pixels by its transform. OD listed the lamp 2 tiles around it and the coin
        # 4 tiles to its right (transform pixels taken as tiles), not on its own tile.
        def at(x, y):
            return (x - 1) * 32 + 16, (7 - y) * 32 + 16

        for name, x, y, listed in (("lamp", 2, 6, True), ("lamp", 3, 5, False), ("lamp", 4, 6, False),
                                   ("coin", 2, 2, True), ("coin", 6, 2, False), ("coin", 5, 2, False),
                                   # T68 part 2: the KEEP_TOGETHER marine at (6,6); OD listed it up to 4 tiles away
                                   # (the empty margin of the group texture)
                                   ("marine", 6, 6, True), ("marine", 7, 7, False), ("marine", 5, 6, False),
                                   ("marine", 6, 5, False), ("marine", 7, 5, False), ("marine", 4, 6, False),
                                   ("marine", 6, 3, False), ("marine", 3, 5, False)):
            items = p.context(*at(x, y)).get("items") or []
            if (name in items) != listed:
                fails.append(f"{case}: T68: menu at ({x},{y}) {items}, {name} {'expected' if listed else 'not expected'}")
            p.context_close()
        return fails
    except ProbeError as e:
        return [f"{case}: probe: {e}"]


def run_dragptr(case, golden):
    """The pointer while an atom is dragged (scenes/dragptr; playtest T15). Recorded on BYOND 516 with a real drag
    (E:/ToolData/AI-tools/opendream/dragcursor.py): MOUSE_ACTIVE_POINTER and MOUSE_DRAG_POINTER show an arrow over a
    dotted box, over a drop zone the box gets a plus; MOUSE_INACTIVE_POINTER and the default show the normal
    pointer, also over a drop zone. OD showed a crosshair, and a hand over every drop zone."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []

    def at(x, y):
        return (x - 0.5) * 32, (5 - y + 0.5) * 32

    # obj tile x on row 3: over the floor below it, over the drop zone at (3,1)
    want = {"inactive": (1, "default", "default"), "active": (2, "drag", "drop"), "drag": (3, "drag", None),
            "default": (5, "default", "default")}
    try:
        p.wait_ready()
        for name, (x, floor, zone) in want.items():
            p.press(*at(x, 3))
            got_floor = p.hover(*at(x, 2)).get("cursor")
            got_zone = p.hover(*at(3, 1)).get("cursor")
            p.release(*at(x, 2))
            if got_floor != floor:
                fails.append(f"{case}: {name} dragged over the floor: pointer {got_floor}, BYOND {floor}")
            if zone and got_zone != zone:
                fails.append(f"{case}: {name} dragged over the drop zone: pointer {got_zone}, BYOND {zone}")
        return fails
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]


def run_eyepod(case, golden):
    """client.eye on the obj that holds the mob (scenes/eyepod; TGMC's cryo pod, playtest T10). OD took the eye as the
    client's mob: in the pod the right-click menu listed objects with no verbs (no sight data), and an "in usr" verb
    of a held item and the mob's own verbs could not be used. BYOND offers them all."""
    p = Probe("odprobe")
    events = HERE.parent / "scenes" / case / "events_od.txt"
    events.unlink(missing_ok=True)
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []

    def log():
        return events.read_text("utf-8", "replace").splitlines() if events.exists() else []

    def wait_line(line, timeout=3.0):
        t0 = time.time()
        while time.time() - t0 < timeout:
            if line in log():
                return True
            time.sleep(0.05)
        return False

    def crate_verbs(at, label):
        m = p.context(*at)
        items = m.get("items") or []
        if "crate" not in items:
            fails.append(f"{case}: {label}: menu entries {items}, no crate")
        else:
            got = p.context_item(items.index("crate")).get("verbs")
            if got != ["Kick"]:
                fails.append(f"{case}: {label}: verbs of the crate {got}, BYOND ['Kick']")
        p.context_close()

    try:
        s = p.wait_ready()
        cx, cy = s["width"] / 2, s["height"] / 2
        if not wait_line("ready", 5):
            return [f"{case}: no Login"]
        crate_verbs((cx, cy - 32), "on the floor")
        p.command("enter-pod")
        if not wait_line("in pod"):
            return fails + [f"{case}: Enter Pod did not run: {log()}"]
        time.sleep(0.3)
        # The eye is the pod at (7,6): the crate at (6,7) is one tile left and one up
        crate_verbs((cx - 32, cy - 32), "in the pod")
        for verb, line in (("use-tool", "tool"), ("ping-me", "ping")):
            p.command(verb)
            if not wait_line(line, 1.5):
                fails.append(f"{case}: in the pod, the command {verb} did not run (BYOND runs it)")
        return fails
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]


def run_menuclose(case, golden):
    """Clicks while the right-click menu is open (scenes/menuclose), sent through the input manager as OS mouse
    buttons. OD's menu took every click outside it and did nothing: a left click left it open, a right click on
    another tile did not open that tile's menu. Now a left click outside closes it and goes no further (Windows
    menu rule, not recorded on BYOND); a right click elsewhere closes it and opens the menu of that place at once.
    Esc, a verb picked, and a lost window focus close it too."""
    p = Probe("odprobe")
    events = HERE.parent / "scenes" / case / "events_od.txt"
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []

    def log():
        return events.read_text("utf-8", "replace") if events.exists() else ""

    def wait_line(start, line, timeout=3.0):
        t0 = time.time()
        while time.time() - t0 < timeout:
            got = log()[start:]
            if line in got.splitlines():
                return got
            time.sleep(0.05)
        return None

    try:
        s = p.wait_ready()
        cx, cy = s["width"] / 2, s["height"] / 2
        # Tiles 5,4 and 3,4, and 7,1: no turf there, and not under the crate's menu
        crate, barrel, nothing = (cx + 32, cy), (cx - 32, cy), (cx + 96, cy + 96)
        outside, other = (cx - 32, cy - 64), (cx, cy + 64)  # tiles 3,6 and 4,2

        def names():
            return [m["items"] for m in p.menus()]

        def opened(label, at, want):
            p.context_close()
            p.mouse(*at, "right")
            if names() != [want]:
                fails.append(f"{case}: {label}: menus {names()}, want [{want}]")
                return False
            return True

        # 1. A left click outside closes the menu. It does not reach Click(): the next click, with no menu, does.
        if opened("right click on the crate", crate, ["crate", "floor"]):
            start = len(log())
            p.mouse(*outside, "left")
            if names():
                fails.append(f"{case}: left click outside: menus {names()} still open, want none")
            p.mouse(*other, "left")
            got = wait_line(start, "Click object=4,2")
            if got is None:
                fails.append(f"{case}: left click with no menu gave no Click(): {log()[start:].splitlines()}")
            elif "Click object=3,6" in got.splitlines():
                fails.append(f"{case}: the left click that closed the menu also reached Click() (Windows menu: not)")

        # 2. A right click on another tile: one menu, of that tile
        if opened("right click on the crate", crate, ["crate", "floor"]):
            p.mouse(*barrel, "right")
            if names() != [["barrel", "floor"]]:
                fails.append(f"{case}: right click on the barrel with the crate's menu open: menus {names()}, "
                             f"want [['barrel', 'floor']]")

        # 3. A right click on a place with nothing to list only closes it
        if opened("right click on the crate", crate, ["crate", "floor"]):
            p.mouse(*nothing, "right")
            if names():
                fails.append(f"{case}: right click where nothing is listed: menus {names()}, want none")

        # 4. Esc closes it
        if opened("right click on the crate", crate, ["crate", "floor"]):
            p.keys("{ESC}")
            if names():
                fails.append(f"{case}: Esc: menus {names()}, want none")

        # 5. A verb picked runs and closes both menus
        if opened("right click on the crate", crate, ["crate", "floor"]):
            start = len(log())
            p.keys("{DOWN}{RIGHT}{ENTER}")
            if wait_line(start, "call=Poke crate") is None:
                fails.append(f"{case}: Poke picked on the crate did not run: {log()[start:].splitlines()}")
            if names():
                fails.append(f"{case}: verb picked: menus {names()}, want none")

        # 6. With the verb submenu open, a left click outside closes both
        if opened("right click on the crate", crate, ["crate", "floor"]):
            p.context_item(0)
            if len(names()) != 2:
                fails.append(f"{case}: crate's verbs: menus {names()}, want the menu and its submenu")
            p.mouse(*outside, "left")
            if names():
                fails.append(f"{case}: left click outside the submenu: menus {names()}, want none")

        # 7. The window loses focus: closed
        if opened("right click on the crate", crate, ["crate", "floor"]):
            p.send("window_focus", "false")  # handled with the next frame's window events
            t0 = time.time()
            while names() and time.time() - t0 < 2:
                time.sleep(0.05)
            if names():
                fails.append(f"{case}: window lost focus: menus {names()}, want none")
            p.send("window_focus", "true")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_statusbubble(case, golden):
    """G5: the name of the atom under the mouse goes to the status bar. /tg/'s map is in pane map_screen, which has
    no on-status; mapwindow, the pane that shows it, has on-status '.winset "status_bar.text=[[*]]"'. OD ran only the
    map's own window's on-status, so /tg/'s status bar stayed empty. Now a window with no on-status passes the text up
    to the window whose child or tab shows it."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []
    try:
        s = p.wait_ready()
        cx, cy = s["width"] / 2, s["height"] / 2
        for at, want in [((cx + 32, cy), "crate"), ((cx, cy + 32), "floor"), ((cx + 32, cy), "crate")]:
            p.hover(*at)
            got = None
            t0 = time.time()
            # A condition wait: 5 s, not 2, for a client slowed by other work on the machine (HARNESS-5)
            while time.time() - t0 < 5:
                got = p.send("winget", "status_bar", "text").get("value")
                if got == want:
                    break
                time.sleep(0.05)
            if got != want:
                fails.append(f"{case}: mouse on the {want}: status_bar.text {got!r}, want {want!r}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_titlescreen(case, golden):
    """Bubberstation's HTML title screen (scenes/titlescreen, the game's sequence): a skin browser over the map shows
    the loading page (its in-load byond:// title_is_ready, output() lines), then a second browse() gives the lobby
    page with its buttons, OBSERVE hides it, and a late browse() to the hidden control must not show it again.
    The game sends its title picture by browse(ICON, "file=loading_screen.gif;display=0"): OD threw "Invalid browse()
    body ... got /icon" for an /icon, which ended the proc before its lobby browse() (no buttons, the screen never
    left). The page's pictures (the /icon one and a plain file sent the same way) must load."""
    p = Probe("odprobe")
    events = HERE.parent / "scenes" / case / "events_od.txt"
    events.unlink(missing_ok=True)
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    # After the scene: the server log has two places (each new server's log starts empty), and before it the path
    # is the previous scene's
    log = server_log()
    start = 0
    fails = []

    def ev():
        return events.read_text("utf-8", "replace").split() if events.exists() else []

    def page(script):
        p.send("jsreplies")
        p.send("js", "title_browser", "(new Image()).src='byond://odlog?text='+encodeURIComponent('probe:pg '+(" +
               script + "))")
        end = time.time() + 3
        while time.time() < end:
            for x in p.send("jsreplies")["replies"]:
                if "pg " in str(x):
                    return str(x).split("pg ", 1)[1]
            time.sleep(0.05)
        return None

    def shown():
        b = [x for x in p.send("browsers")["browsers"] if x["name"] == "title_browser"]
        return (b[0]["visible"] if b else None), p.winget("title_browser", "is-visible")

    pictures = "['bg','plain'].map(function(i){var e=document.getElementById(i);return e&&e.complete?e.naturalWidth:-1;}).join(',')"
    try:
        p.wait_ready()
        time.sleep(1.5)
        loading = page("document.getElementById('terminal') ? document.getElementById('terminal').innerText : 'none'")
        print(f"  {case}: loading page: {str(loading)[:60]!r}, events {ev()}, shown {shown()}")
        if "ready" not in ev():
            fails.append(f"{case}: title_is_ready (a byond:// navigation while the page loads) never came")
        if not loading or "Initialized step" not in loading:
            fails.append(f"{case}: the loading page got no output() lines: {str(loading)[:80]!r}")
        p.command("initdone")
        time.sleep(3)
        lobby = page("document.querySelectorAll('a.menu_button').length")
        pics = page(pictures)
        print(f"  {case}: lobby page: buttons {lobby}, pictures (natural widths) {pics}, shown {shown()}")
        if lobby != "2":
            fails.append(f"{case}: the lobby page (second browse) has {lobby} buttons, want 2")
        if not pics or any(w in ("0", "-1") for w in pics.split(",")):
            fails.append(f"{case}: the page's pictures sent by browse(file=...;display=0) did not load: widths {pics}")
        page("Array.from(document.querySelectorAll('a')).find(function(a){return /observe=1/.test("
             "a.getAttribute('href'))}).click(), 'clicked'")
        time.sleep(2)
        if "observe" not in ev():
            fails.append(f"{case}: the OBSERVE link gave no topic")
        if shown() != (False, "false"):
            fails.append(f"{case}: after observe the title browser is still shown: {shown()}")
        p.command("latebrowse")
        time.sleep(2.5)
        print(f"  {case}: after observe and a late browse(): shown {shown()}")
        if shown() != (False, "false"):
            fails.append(f"{case}: a browse() to the hidden title browser showed it again: {shown()}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    with open(log, "rb") as f:
        f.seek(start)
        text = f.read().decode("utf-8", "replace")
    bad = [l for l in text.splitlines() if "Invalid browse() body" in l]
    if bad:
        fails.append(f"{case}: the server log has {len(bad)} 'Invalid browse() body' lines: {bad[0][:160]}")
    return fails


def run_relnav(case, golden):
    """Relative "?query" links in browse() pages are topics in BYOND at any moment (scenes/relnav). OD took one as a
    topic only when its path matched the browser's live main-frame URL: else the navigation went on, the page
    reloaded and no topic came (cefthread's relative topics step came as [] now and then). Each way must give its
    topic and must not reload the page (its marker stays)."""
    import shutil
    p = Probe("odprobe")
    events = HERE.parent / "scenes" / case / "events_od.txt"
    events.unlink(missing_ok=True)
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def rels():
        return re.findall(r"rel=(\S+)", events.read_text("utf-8", "replace")) if events.exists() else []

    def wait_rel(tag, secs=4):
        end = time.time() + secs
        while time.time() < end:
            if tag in rels():
                return True
            time.sleep(0.05)
        return False

    def marker():
        p.send("jsreplies")
        p.send("js", "pagebrowser", "mark()")
        end = time.time() + 3
        while time.time() < end:
            for r in p.send("jsreplies")["replies"]:
                if "marker " in str(r):
                    return str(r).split("marker ", 1)[1]
            time.sleep(0.05)
        return None

    def keep_log(step):
        log = HERE.parent / "out" / "scene_od_client.log"
        if log.exists():
            shutil.copy(log, HERE.parent / "out" / f"relnav_fail_{step}.log")

    try:
        p.wait_ready()
        time.sleep(1.5)
        start = marker()
        # Two in one script task: Chromium starts the first, the second cancels it; that went wrong now and then
        # (the page reloaded), so it is done 10 times
        steps = [("now", "now('n1')", ["n1"]), ("again", "now('n2')", ["n2"])] + \
            [(f"two{i}", f"two('t{i}')", [f"t{i}b"]) for i in range(10)] + \
            [("hash", "hashthen('h')", ["h"]), ("frame", "framego('f')", ["f"])]
        for name, script, want in steps:
            p.send("js", "pagebrowser", script)
            got = all(wait_rel(t) for t in want)
            time.sleep(0.3)
            now = marker()
            print(f"  {case}: {name}: topics {rels()}, page kept {now == start}")
            if not got or now != start:
                keep_log(name)
                fails.append(f"{case}: {name}: want topics {want}, got {rels()}; page reloaded {now != start}")
        # The page browse()d again, and the new page navigates "?rel=load" while it still loads
        p.command("loadnav")
        got = wait_rel("load", 6)
        time.sleep(1)
        # The page must still load to its end (a navigation while it loads stopped the load, even when cancelled)
        p.send("jsreplies")
        p.send("js", "pagebrowser", "whole()")
        whole = None
        end = time.time() + 3
        while time.time() < end and whole is None:
            whole = next((str(r).split("whole ", 1)[1] for r in p.send("jsreplies")["replies"] if "whole " in str(r)), None)
            time.sleep(0.05)
        print(f"  {case}: during load: topics {rels()}; page (end text, iframe, state) {whole}")
        if not got:
            keep_log("load")
            fails.append(f"{case}: a ?link while the page loads: no topic (got {rels()})")
        if whole != "true true complete":
            keep_log("whole")
            fails.append(f"{case}: a ?link while the page loads: the page did not load to its end ({whole}, want "
                         f"'true true complete')")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_fsfit(case, golden):
    """UI-45: the games set is-fullscreen and read the window's sizes in the same proc (tg fit_viewport); BYOND has the
    window at its new size when the winset returns. OD's window took its size some frames later, so those wingets
    gave the old sizes (a wrong splitter, black bars). A probe client cannot go fullscreen in the background: with
    opendream.test_fullscreen_size its window takes that size instead, as late as a real switch. Want: the wingets
    right after the winset equal the settled ones (1 s later), on entering and on leaving, and leaving gives the old
    sizes back."""
    p = Probe("odprobe")
    events = HERE.parent / "scenes" / case / "events_od.txt"
    events.unlink(missing_ok=True)
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        time.sleep(1)
        # The scene's client/New sets is-fullscreen=true before the skin is there (TGMC's start with the preference on)
        early = (p.send("oswindows").get("fullscreen"), p.winget("mainwindow", "is-fullscreen"))
        print(f"  {case}: after a winset is-fullscreen=true in client/New: client fullscreen, winget {early}")
        if early != (True, "true"):
            fails.append(f"{case}: is-fullscreen=true sent in client/New (before the skin): client fullscreen, winget "
                         f"{early}, want (True, 'true')")
        p.command(".winset mainwindow.is-fullscreen=false")
        time.sleep(0.5)
        p.set_cvar("opendream.test_fullscreen_size", "900x640")  # A scene client is reused: set at run time
        time.sleep(0.5)
        windowed = p.winget("mainwindow", "size")
        # Then with the window's resize 30 frames late (opendream.test_fullscreen_delay: a slow real switch, a loaded
        # PC): the race shows each time if wingets do not wait for it
        for n, delay in ((1, 0), (0, 0), (1, 30), (0, 30), (1, 30), (0, 30)):
            p.set_cvar("opendream.test_fullscreen_delay", str(delay))
            before = events.read_text("utf-8", "replace").count("fsfit") if events.exists() else 0
            p.command(f"fsfit {n}")
            end = time.time() + 15
            lines = []
            while time.time() < end:
                lines = [l for l in (events.read_text("utf-8", "replace") if events.exists() else "").splitlines()
                         if l.startswith("fsfit")]
                if len(lines) > before:
                    break
                time.sleep(0.1)
            if len(lines) <= before:
                return fails + [f"{case}: no answer to fsfit {n}"]
            _, first, settled = lines[-1].split("|")
            # The map's picture box at the settled size: fit in the control (one side full, centred)
            rects = p.send("skinrects")["rects"]
            ctrl = next((r for r in rects if r.startswith("mapwindow.map ")), "")
            draw = next((r for r in rects if r.startswith("mapwindow.map.draw ")), "")
            cw, ch = (int(v) for v in re.search(r"size=(\d+)x(\d+)", ctrl).groups())
            dx, dy, dw, dh = (int(v) for v in re.search(r"at=(-?\d+),(-?\d+) size=(\d+)x(\d+)", draw).groups())
            fits = (dw == cw or dh == ch) and dw <= cw and dh <= ch and abs((cw - dw) - 2 * dx) <= 1 \
                and abs((ch - dh) - 2 * dy) <= 1
            print(f"  {case}: is-fullscreen={n} (resize {delay} frames late): at once {first!r}, settled {settled!r}; "
                  f"map {cw}x{ch}, picture {dw}x{dh} at {dx},{dy}")
            if first != settled:
                fails.append(f"{case}: is-fullscreen={n} (resize {delay} frames late): the sizes read at once were "
                             f"{first!r}, settled {settled!r}: the games' fit-viewport reads the old size")
            if not fits:
                fails.append(f"{case}: is-fullscreen={n}: map {cw}x{ch} but its picture {dw}x{dh} at {dx},{dy} "
                             f"(not fitted to the new size)")
            if n == 0 and settled.split()[0] != windowed:
                fails.append(f"{case}: is-fullscreen=0: window {settled.split()[0]}, want the old {windowed}")
            if n == 1 and settled.split()[0] == windowed:
                fails.append(f"{case}: is-fullscreen=1: the window kept its size {windowed} (test switch not working)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_browsefocus(case, golden):
    """UI-39 (TGMC sleeper console vs the say box): a browse() window that is open and gets its page again (the
    sleeper re-sends it on each update) took the keys from the control the player typed in. BYOND: a browse() that
    opens a window activates it (keys to the page); one to an open window only changes its page. Steps: a new window
    takes the keys; then with the input bar focused, then the say box page focused, the window gets 8 pages (2 ticks
    apart) while the probe types: the focus stays and every key arrives."""
    p = Probe("odprobe")
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def focus():
        return p.focus().get("focus")

    def wait_focus(want, secs=4):
        end = time.time() + secs
        while time.time() < end and focus() != want:
            time.sleep(0.05)
        return focus()

    def shown(name, secs=6):
        end = time.time() + secs
        while time.time() < end:
            if any(x["name"] == name and x.get("visible") for x in p.popups()):
                return True
            time.sleep(0.05)
        return False

    def type_during_refresh(text):
        """refresh 8 (about 1.6 s of page re-sends) while the keys go one at a time; then the focus"""
        p.command("refresh 8")
        time.sleep(0.2)
        foci = set()
        for ch in text:
            p.send("keys", ch)
            foci.add(focus())
            time.sleep(0.15)
        time.sleep(1.0)
        foci.add(focus())
        return foci

    try:
        p.wait_ready()
        # 1. A browse() that opens the window gives it the keys
        p.command("sleeper")
        if not shown("sleeper"):
            return [f"{case}: the sleeper window did not show"]
        got = wait_focus("sleeper.browser")
        print(f"  {case}: new window: focus {got}")
        if got != "sleeper.browser":
            fails.append(f"{case}: a browse() that opened a window left the keys on {got}, BYOND gives them to it")

        # 2. The input bar keeps the keys while the window gets new pages
        p.command(".winset input.focus=true")
        start = wait_focus("mainwindow.input")
        # Words with no space: the probe splits its arguments on spaces
        foci = type_during_refresh("helloworld")
        text = p.send("winget", "input", "text").get("value")
        print(f"  {case}: input bar: focus {start} then {sorted(map(str, foci))}, text {text!r}")
        if foci != {"mainwindow.input"} or "helloworld" not in str(text):
            fails.append(f"{case}: typing in the input bar while the window updated: focus went to "
                         f"{sorted(map(str, foci))}, text {text!r}, want the input bar to keep it and 'helloworld'")

        # 3. The say box page keeps the keys while the window gets new pages
        p.command(".winset input.text=")
        p.command(".winset saybrowser.focus=true")
        start = wait_focus("mainwindow.saybrowser")
        p.send("js", "saybrowser", "document.getElementById('t').focus()")  # The text box in the page, as TGUI say does
        time.sleep(0.3)
        foci = type_during_refresh("sayagain")
        p.send("jsreplies")
        p.send("js", "saybrowser", "(new Image()).src = 'byond://odlog?text=' + "
                                   "encodeURIComponent('probe:say ' + document.getElementById('t').value)")
        said = ""
        end = time.time() + 3
        while time.time() < end and not said:
            said = next((str(r) for r in p.send("jsreplies")["replies"] if "say " in str(r)), "")
            time.sleep(0.1)
        print(f"  {case}: say box: focus {start} then {sorted(map(str, foci))}, page text {said!r}")
        if foci != {"mainwindow.saybrowser"} or "sayagain" not in said:
            fails.append(f"{case}: typing in the say box while the window updated: focus went to "
                         f"{sorted(map(str, foci))}, page text {said!r}, want the say box to keep it and 'sayagain'")

        # 4. A window closed by browse(null) and opened again by browse() takes the keys again
        p.command("sleeperclose")
        time.sleep(0.5)
        p.command("sleeper")
        shown("sleeper")
        got = wait_focus("sleeper.browser")
        print(f"  {case}: reopened window: focus {got}")
        if got != "sleeper.browser":
            fails.append(f"{case}: a browse() that opened the closed window again left the keys on {got}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_sayfullscreen(case, golden):
    """UI-38: with the main window fullscreen, the say box (scenes/sayfocus, TGMC's tgui_say: a window of its own)
    showed as a second OS window over the game; Windows then stopped presenting the fullscreen game directly and the
    screen flashed black at each open and close. Now it is drawn inside the main window. A probe client keeps its OS
    window windowed, but takes is-fullscreen (the rule works on it). Checks: no OS window but the main one at any step;
    the box takes the keys, gets the typed text, Enter sends it and Esc closes, the keys go back to the map; leaving
    and entering fullscreen while the box is open moves it between the two kinds with its text and the keys kept."""
    p = Probe("odprobe")
    events = HERE.parent / "scenes" / "sayfocus" / "events_od.txt"
    events.unlink(missing_ok=True)
    odh("scene", "sayfocus", 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []

    def state():
        got = p.send("oswindows")
        others = [w for w in got["windows"] if w["id"] != 1]
        return got.get("fullscreen"), got.get("in_client", []), others

    def wait(test, secs=4):
        end = time.time() + secs
        while time.time() < end:
            if test():
                return True
            time.sleep(0.05)
        return False

    def focus():
        return p.focus().get("focus")

    def page_text():
        p.send("jsreplies")
        p.send("js", "saywin.browser", "(new Image()).src='byond://odlog?text='+encodeURIComponent('probe:text '+"
                                       "document.getElementById('t').value)")
        end = time.time() + 3
        while time.time() < end:
            for r in p.send("jsreplies")["replies"]:
                if "text " in str(r):
                    return str(r).split("text ", 1)[1]
            time.sleep(0.05)
        return None

    def type_word(word):
        for ch in word:
            p.send("keys", ch)
            time.sleep(0.05)

    try:
        p.wait_ready()
        time.sleep(1)
        p.command(".winset mainwindow.is-fullscreen=true")
        wait(lambda: "saywin" in state()[1])
        full, inside, others = state()
        print(f"  {case}: fullscreen {full}: in-client {inside}, other OS windows {[w.get('title') for w in others]}")
        if not full or "saywin" not in inside or others:
            return [f"{case}: fullscreen {full}: say window in-client {inside}, other OS windows {others}, want it "
                    f"in-client and no OS window but the main one"]

        # Open (T), type, Enter sends
        p.command("sayopen")
        got = wait(lambda: focus() == "saywin.browser")
        shown = p.winget("saywin", "is-visible")
        _, inside, others = state()
        print(f"  {case}: opened: shown {shown}, focus {focus()}, in-client {inside}, other OS windows {len(others)}")
        if not got or shown != "true" or others or "saywin" not in inside:
            fails.append(f"{case}: opened in fullscreen: shown {shown}, focus {focus()}, other OS windows {others}")
        type_word("hello")
        text = page_text()
        p.send("keys", "{ENTER}")
        wait(lambda: events.exists() and "said_hello" in events.read_text("utf-8", "replace"))
        said = events.read_text("utf-8", "replace") if events.exists() else ""
        wait(lambda: p.winget("saywin", "is-visible") == "false")
        after = (p.winget("saywin", "is-visible"), focus())
        print(f"  {case}: typed {text!r}, sent {said.strip()!r}, after Enter (shown, focus) {after}")
        if text != "hello" or "said_hello" not in said or after != ("false", None):
            fails.append(f"{case}: typing and Enter in fullscreen: page text {text!r}, server got {said.strip()!r}, "
                         f"after (shown, focus) {after}, want 'hello', said_hello, ('false', None)")

        # Open, Esc closes, keys back to the map
        p.command("sayopen")
        wait(lambda: focus() == "saywin.browser")
        p.send("keys", "{ESC}")
        wait(lambda: p.winget("saywin", "is-visible") == "false")
        after = (p.winget("saywin", "is-visible"), focus())
        if after != ("false", None):
            fails.append(f"{case}: Esc in fullscreen: (shown, focus) {after}, want ('false', None)")

        # Open, type, leave fullscreen with the box open: an OS window again, text and keys kept; then back
        p.command("sayopen")
        wait(lambda: focus() == "saywin.browser")
        type_word("abc")
        p.command(".winset mainwindow.is-fullscreen=false")
        wait(lambda: not state()[1] and any(w["visible"] for w in state()[2]))
        _, inside, others = state()
        text, keys = page_text(), focus()
        print(f"  {case}: fullscreen off while open: in-client {inside}, shown OS windows "
              f"{len([w for w in others if w['visible']])}, text {text!r}, focus {keys}")
        if inside or not any(w["visible"] for w in others) or text != "abc" or keys != "saywin.browser":
            fails.append(f"{case}: fullscreen left with the box open: in-client {inside}, OS windows {others}, text "
                         f"{text!r}, focus {keys}, want a shown OS window with 'abc' and the keys")
        p.command(".winset mainwindow.is-fullscreen=true")
        wait(lambda: "saywin" in state()[1])
        type_word("d")
        _, inside, others = state()
        text, keys = page_text(), focus()
        print(f"  {case}: fullscreen on while open: in-client {inside}, other OS windows {len(others)}, text {text!r}, "
              f"focus {keys}")
        if "saywin" not in inside or others or text != "abcd" or keys != "saywin.browser":
            fails.append(f"{case}: fullscreen entered with the box open: in-client {inside}, OS windows {others}, "
                         f"text {text!r}, focus {keys}, want it in-client with 'abcd' and the keys")
        p.command(".winset mainwindow.is-fullscreen=false")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_sayfocus(case, golden):
    """A hidden skin window shown with winset takes keyboard focus, as BYOND (scenes/sayfocus, TGMC's say box). OD
    showed the window but left focus on the map: T opened the say box, but keys still moved the mob and Esc did
    nothing."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        p.wait_ready()
        time.sleep(1)
        def focus_on(want, tries=40):
            got = None
            for _ in range(tries):
                got = p.focus().get("focus")
                if got == want:
                    return None
                time.sleep(0.1)
            return got

        # focus=true on the hidden box at login must not take the keyboard (TGMC admins could not move)
        if (got := p.focus().get("focus")) is not None:
            return [f"{case}: focus on {got} at login: winset focus=true on a hidden window took the keyboard"]
        p.command("sayopen")  # TGMC T: winset command=".output ...:update <encoded json>", focus=true
        if (got := focus_on("saywin.browser")) is not None:
            return [f"{case}: focus on {got} after the say window was shown, BYOND saywin.browser"]
        if (shown := p.winget("saywin", "is-visible")) != "true":
            return [f"{case}: the page's winset (with tgui's empty id=) did not show the window (is-visible {shown})"]
        # A click on the map takes focus; T again (winset focus=true on the shown window) must give it back
        p.command(".winset map.focus=true")
        if (got := focus_on(None, 20)) is not None:
            return [f"{case}: map.focus=true left focus on {got}"]
        p.command("sayagain")
        if (got := focus_on("saywin.browser")) is not None:
            return [f"{case}: winset saywin.browser focus=true left focus on {got}"]
        # T14: a long text makes tgui-say set a bigger size on the window and the browser (Byond.winset(null, ...)).
        # The contents must fill the window: OD grew the OS window only, so the box sat 20 px down and was cut off.
        p.send("js", "saywin.browser", "location.href='byond://winset?id=&saywin.size=231x70&saywin.browser.size=231x70'")
        for _ in range(30):
            if p.winget("saywin", "size") == "231x70":
                break
            time.sleep(0.1)
        grown = (p.winget("saywin", "size"), p.winget("saywin.browser", "pos"), p.winget("saywin.browser", "size"))
        if grown != ("231x70", "0,0", "231x70"):
            return [f"{case}: after the page set 231x70: window size, browser pos and size {grown}, want "
                    f"('231x70', '0,0', '231x70')"]
        # Enter sends the text: tgui-say hides the window and sets 231x30 in one winset, then shows it at the next
        # T. A resize of a hidden window sent no event: shown again, the OS window was 231x30 but its UI root kept
        # 231x70, so the 30 px bar was drawn squeezed in the middle with white above and below.
        p.send("js", "saywin.browser", "location.href='byond://winset?id=&saywin.is-visible=false"
               "&saywin.size=231x30&saywin.browser.size=231x30'")
        for _ in range(30):
            if p.winget("saywin", "is-visible") == "false":
                break
            time.sleep(0.1)
        time.sleep(0.3)
        p.send("js", "saywin.browser", "location.href='byond://winset?id=&saywin.is-visible=true'")
        shown = []
        for _ in range(30):
            shown = [w for w in p.send("oswindows")["windows"] if w["id"] != 1 and w["visible"]]
            if len(shown) == 1 and shown[0]["root"] == "<231  30>":
                break
            time.sleep(0.1)
        else:
            return [f"{case}: hidden, set to 231x30 and shown again: shown OS windows (size, UI root) "
                    f"{[(w['size'], w['root']) for w in shown]}, want one 231x30 with root 231x30"]
        # tgui-say multiplies its sizes by devicePixelRatio (display pixels, as BYOND takes them). At UI scale 1.25
        # the page must still be 231x30 CSS px: OD took 288.75x37.5 as UI units, so the page was 288x38 CSS px, cut
        # off at the bottom and right of its window, and blurred
        p.set_cvar("display.uiScale", "1.25")
        try:
            time.sleep(0.3)
            p.send("js", "saywin.browser", "location.href='byond://winset?id=&saywin.size='+(231*devicePixelRatio)+'x'"
                   "+(30*devicePixelRatio)+'&saywin.browser.size='+(231*devicePixelRatio)+'x'+(30*devicePixelRatio)")
            page = None
            for _ in range(30):
                page = p.js_eval("saywin.browser", "devicePixelRatio+' '+innerWidth+'x'+innerHeight")
                if page == "1.25 231x30":
                    break
                time.sleep(0.1)
            if page != "1.25 231x30":
                return [f"{case}: at UI scale 1.25 the page set its size times devicePixelRatio: page "
                        f"(dpr, CSS size) {page!r}, want '1.25 231x30'"]
        finally:
            p.set_cvar("display.uiScale", "1")
        p.send("js", "saywin.browser", "location.href='byond://winset?id=&saywin.size=231x30&saywin.browser.size=231x30'")
        # Esc, with no click on the window, reaches the page: it hides the window
        # (TGMC binds Escape: the bound key took the keyboard from the box when the mouse was not over it)
        p.keys("{ESC}")
        for _ in range(30):
            if p.winget("saywin", "is-visible") == "false":
                break
            time.sleep(0.1)
        else:
            return [f"{case}: Esc did not close the say window (is-visible {p.winget('saywin', 'is-visible')})"]
        # A bound key (K) is the text field's while it has the keyboard, and the macro's when nothing has
        events = HERE.parent / "scenes" / case / "events_od.txt"
        events.unlink(missing_ok=True)
        p.command(".winset input.focus=true")
        if (got := focus_on("mainwindow.input")) is not None:
            return [f"{case}: input.focus=true left focus on {got}"]
        p.keys("k")
        time.sleep(0.5)
        if events.exists():
            return [f"{case}: the K macro ran while the input had the keyboard"]
        p.command(".winset map.focus=true")
        focus_on(None, 20)
        p.keys("k")
        for _ in range(20):
            if events.exists():
                return []
            time.sleep(0.1)
        return [f"{case}: the K macro did not run with nothing focused"]
    except ProbeError as e:
        return [f"{case}: probe: {e}"]


def run_turfflip(case, golden):
    """A turf that gets a new look every tick stays drawn, and so do the tiles behind it. The client hid a turf whose
    new appearance had not come yet, and the view algorithm then hid the tiles behind it: TGMC lighting changes
    turf underlays, so shooting flashed black tiles. 40 screen dumps; every one must have all 25 floors and the
    changing underlay."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    missing = 0
    try:
        p.wait_ready()
        for _ in range(40):
            s = p.screen()
            floors = sum(x["icon_state"] == "floor" for x in s["sprites"])
            if floors < 25 or not any(x["icon_state"] == "white" for x in s["sprites"]):
                missing += 1
            time.sleep(0.03)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return [f"{case}: tiles missing in {missing} of 40 frames"] if missing else []


def run_planeswap(case, golden):
    """Entering a new body swaps the HUD plane masters for new objects in one tick (TGMC). The new plane master's
    appearance came a frame or more after the old one went, and the plane drew without a master: a flash (TGMC's
    lighting plate, plane 20). 300 frames (5 s at the scene's client.fps 60; a swap each second) over several body
    swaps; every frame must have the plane master. It was 900 frames, chosen for 4 s at 240 Hz before clients drew
    at client.fps: 15 s at 60."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        r = p.framewatch(300)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    if r["not_drawn"] or r["no_plane_master"]:
        return [f"{case}: {r['no_plane_master']} frames without the plane master, {r['not_drawn']} not drawn; "
                f"runs {r['runs'][:12]}"]
    return []


def run_relayswap(case, golden):
    """Entering a new body swaps the HUD's render relays for new objects in one tick (TGMC). The plane masters were
    held until the new ones came (planeswap), the relays not: with no relay drawing the plane's render target, the
    view went black, HUD and all. 300 frames (5 s at 60, a swap each second; was 900, see planeswap) over several
    swaps; every frame must have the relay."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        r = p.framewatch(300)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    lost = [x for x in r["lost"] if "r*game|10" in x]
    fails = []
    if r["not_drawn"] or lost:
        fails.append(f"{case}: {len(lost)} frames without the relay, {r['not_drawn']} not drawn; {lost[:6]}")
    # The first body's extra relay went with that body; a screen object with no screen_loc must not keep it
    if "r*game|11" in r.get("last_planes", ""):
        fails.append(f"{case}: the removed relay is still drawn: {r['last_planes']}")
    return fails


def run_relayorder(case, golden):
    """G14 (/tg/: one darker frame while walking, new tiles unlit). /tg/ relays its overlay lighting plane (21,
    render_target) down to the turf lighting plane (12). OD drew planes from low to high: the relay read the render
    target before it was drawn in that frame, from a pool texture that, when a render target came or went, last held
    another plane (scenes/relayorder: the white "*mask" every 5 ticks, the view 40 % darker for a frame). Counters:
    no render_source read before its render target is drawn; film: no frame darker than the rest."""
    import numpy as np
    from PIL import Image
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        before = p.send("status")
        r = p.framedump(120, 120)
        after = p.send("status")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    means = []
    for f in sorted((p.dir / "framedump").glob("*.png")):
        im = np.asarray(Image.open(f).convert("L"), dtype=np.float32)
        means.append(im[im.shape[0] // 4:3 * im.shape[0] // 4, im.shape[1] // 4:3 * im.shape[1] // 4].mean())
    fails = []
    early = after["early_source_reads"] - before["early_source_reads"]
    foreign = after["frames_foreign_source"] - before["frames_foreign_source"]
    frames = after["frames"] - before["frames"]
    if early or foreign:
        fails.append(f"{case}: {early} render_source reads before their render target was drawn, {foreign} of "
                     f"{frames} frames read the image of another one; last {after.get('last_foreign_source')}")
    if not means:
        return fails + [f"{case}: no frames dumped ({r})"]
    top = max(means)
    dark = [round(m, 1) for m in means if m < top * 0.9]
    if dark:
        fails.append(f"{case}: {len(dark)} of {len(means)} kept frames darker than the brightest ({top:.1f}): {dark[:8]}")
    return fails


def run_parallelstart(case, golden):
    """A parallel animation runs beside an endless one, from the vars at the call (scenes/parallelstart: pixel_x set
    to 0 and a 1 s slide to 16 in one tick, while a 40 s turn runs). OD drew no slide: the turn held every var
    that differed from its start, and the parallel step started from the old pixel_x. The crate must pass places
    between its ends (the turn alone moves it a few px)."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0)
    xs, turns = set(), set()
    try:
        p.wait_ready()
        t_end = time.time() + 4.5  # one 4 s cycle
        while time.time() < t_end:
            for s in p.screen()["sprites"]:
                if s.get("name") == "crate":
                    xs.add(round(s["x"]))
                    turns.add(round(s["transform"][0], 2))
            time.sleep(0.02)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    fails = []
    # The crate is made and animated in one tick: the animation came before the crate, and OD dropped it
    if len(turns) < 3:
        fails.append(f"{case}: the crate did not turn (transform a {sorted(turns)})")
    if not xs or max(xs) - min(xs) < 12:
        fails.append(f"{case}: the crate did not slide (places {sorted(xs)})")
    elif len([x for x in xs if min(xs) + 4 < x < max(xs) - 4]) < 2:
        fails.append(f"{case}: the slide jumped, places {sorted(xs)}")
    return fails


def run_newlookanim(case, golden):
    """An animation to looks the client does not have yet (scenes/newlookanim: every 1.5 s a reset, a grow to a new
    size and a fade, in one tick). The sprite state waited for the new end look; it came after the animations
    started and became their base, so OD showed the end look all cycle (TGMC's animation_destruction_fade, flaky in
    case animations). The arrow must pass sizes and alphas between the ends."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    scales, alphas = set(), set()

    def grew():
        return len([v for v in scales if 1.01 < v < 1.09]) >= 2

    def faded():
        return len([v for v in alphas if 0.1 < v < 0.9]) >= 2

    try:
        p.wait_ready()
        # Until both are seen; two cycles (3.2 s) on a quiet machine. Up to 8 s: a loaded machine gives fewer
        # samples a cycle and slower ticks (HARNESS-5). The fault shows the end look all cycle: never both.
        t_end = time.time() + 8
        while time.time() < t_end and not (grew() and faded()):
            for s in p.screen()["sprites"]:
                if s.get("name") == "arrow":
                    scales.add(round((s.get("transform") or [1])[0], 2))
                    alphas.add(round(s.get("alpha", 1), 2))
            time.sleep(0.02)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    fails = []
    if not grew():
        fails.append(f"{case}: the arrow did not grow (scales {sorted(scales)})")
    if not faded():
        fails.append(f"{case}: the arrow did not fade (alphas {sorted(alphas)})")
    return fails


def run_lostanim(case, golden):
    """Animations of atoms that never reach the client (scenes/lostanim: five atoms made, animated and deleted in
    one tick, 1 s after login). The client holds an animation until its atom comes; it held these for ever. They
    must be held (the case would test nothing else) and dropped within 2 s. Held is read from a count the client
    keeps: with a slow start the probe was ready after the holds were dropped, and the case failed for no fault."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def held():
        return len((p.send("status").get("waiting_animations") or "").split())

    try:
        p.wait_ready()
        deadline = time.time() + 6
        while held() == 0 and not p.send("status").get("held_animations_total"):
            if time.time() > deadline:
                return [f"{case}: no animation was held; the scene did not do what it is for"]
            time.sleep(0.05)
        t0 = time.time()
        while (n := held()) > 0:
            if time.time() - t0 > 4:
                return [f"{case}: {n} atoms still hold animations {time.time() - t0:.1f} s on, the atoms never come"]
            time.sleep(0.05)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return []


def run_wheelradial(case, golden):
    """Mouse wheel and radial menu clicks (scenes/wheelradial). TGMC moves or looks up and down with Ctrl/Shift +
    wheel through atom/MouseWheel(): OD never sent the wheel. TGMC radial slices are in the vis_contents of an image
    on the anchor, each with its own Click(): OD gave the clicks to the anchor, and a slice with mouse_opacity 0
    still took them."""
    p = Probe("odprobe")
    events = HERE.parent / "scenes" / case / "events_od.txt"
    odh("scene", case, 450, 450, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def lines():
        return [ln for ln in (events.read_text("utf-8", "replace") if events.exists() else "").splitlines() if ln]

    def after(action, want, timeout=3.0):
        # The new lines once one has the wanted start (or the time is up)
        n = len(lines())
        action()
        end = time.time() + timeout
        while time.time() < end:
            new = lines()[n:]
            if any(ln.startswith(want) for ln in new):
                time.sleep(0.1)  # a second line of the same input
                return lines()[n:]
            time.sleep(0.03)
        return lines()[n:]

    try:
        s = p.wait_ready()
        w, h = s["width"], s["height"]

        def at(x, y):  # tile centre, view 4 around 5,5
            return (x - 0.5) / 9 * w, (9.5 - y) / 9 * h

        def click(x, y):
            p.press(*at(x, y))
            time.sleep(0.05)
            p.release(*at(x, y))

        got = after(lambda: click(4, 5), "Click")
        if "Click slice" not in got:
            fails.append(f"{case}: click on the slice gave {got}, want 'Click slice'")
        got = after(lambda: click(3, 6), "Click")
        if "Click turf=3,6" not in got:
            fails.append(f"{case}: click on the hidden slice (mouse_opacity 0) gave {got}, want 'Click turf=3,6'")
        got = after(lambda: p.hover(*at(4, 5)), "MouseEntered", timeout=1.5)
        if "MouseEntered slice" not in got and "MouseEntered slice" not in lines():
            fails.append(f"{case}: hover on the slice gave no 'MouseEntered slice' ({got})")

        got = after(lambda: p.wheel(*at(6, 5), 1, "shift"), "MouseWheel")
        want = "MouseWheel floor dx=0 dy=120 loc=6,5 control=mainwindow.map shift=1 ctrl=0"
        if want not in got:
            fails.append(f"{case}: shift+wheel up gave {got}, want '{want}'")
        got = after(lambda: p.wheel(*at(4, 4), -1, "ctrl"), "MouseWheel")
        want = "MouseWheel floor dx=0 dy=-120 loc=4,4 control=mainwindow.map shift=0 ctrl=1"
        if want not in got:
            fails.append(f"{case}: ctrl+wheel down gave {got}, want '{want}'")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def movelag_ms(p, steps=6):
    """Median ms from a key (D, then A, in turns) to the first frame the walker has moved, timed in the client"""
    times = []
    for i in range(steps):
        # What the Any macro runs
        r = p.movetime("white", "KeyDown " + ("D" if i % 2 == 0 else "A"))
        if r.get("moved") in (True, "true", "True"):
            times.append(float(r["ms"]))
        time.sleep(0.25)  # the glide (4 ticks) ends
    times.sort()
    return times[len(times) // 2] if times else None


def run_movelag(case, golden):
    """Key to the first frame of the move (scenes/movelag, 20 fps, timed in the client). The client kept 4 game
    states buffered (Robust's net.interp and net.buffer_size 2): ~270 ms, movement felt slow in TGMC. With each
    state applied when it comes, ~85 ms: the state still waited for the client's next tick. Now a tick runs as soon
    as a state is here (StateArrivalSystem): 12-58 ms, the wait for the server tick and a frame, as BYOND."""
    p = Probe("odprobe")
    odh("scene", case, 400, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        time.sleep(0.5)
        ms = movelag_ms(p)
        if ms is not None and ms >= 65:
            # Wall-clock time: other work on the machine adds to it (HARNESS-5: 75 once in a batch). The faults
            # (85 and 250) stay over the limit each time, so a second median decides.
            print(f"  {case}: {ms:.0f} ms key to move, over 65: measured again once (machine load?)")
            ms = movelag_ms(p)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    if ms is None:
        return [f"{case}: the walker did not move"]
    print(f"  {case}: {ms:.0f} ms key to move")
    return [] if ms < 65 else [f"{case}: {ms:.0f} ms from key to move, want under 65 (a server tick and a frame; ~85 when states waited for a client tick, ~250 with 4 buffered)"]


def run_newlooks(case, golden):
    """New appearances come with the states that use them (scenes/newlooks: a new colour every tick). OD sent them
    one tick later, so the client waited a tick on each one and drew the old look: TGMC flashed on a z change or a
    body swap, when plane masters and relays change in one tick."""
    p = Probe("odprobe")
    odh("scene", case, 300, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        time.sleep(0.3)
        s0 = p.send("status")
        time.sleep(2)  # 40 new looks
        s1 = p.send("status")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = int(s1["frames"]) - int(s0["frames"])
    stale = int(s1["frames_waiting_appearance"]) - int(s0["frames_waiting_appearance"])
    print(f"  {case}: {stale} of {frames} frames drawn the old look")
    return [] if stale <= frames * 0.05 else [f"{case}: {stale} of {frames} frames drawn while a state waited for its appearance"]


def run_parallax(case, golden):
    """TGMC parallax scrolls: update_parallax() animates the layers' pixel_w (scenes/parallax, SCROLL). The layers
    are vis_contents members in nullspace, and OD sent animations only to clients in PVS range of the entity:
    none, so the parallax never moved."""
    # KEEP_TOGETHER: the probe sees only the group, so two screenshots 1 s apart must differ in the space part
    from PIL import Image, ImageChops
    shots = []
    for wait in (1, 2):
        odh("scene", case, 500, 500, "--od-only", "--wait", wait, "--shot")
        shots.append(Image.open(OUT / f"scene_{case}_od.png").convert("RGB"))
    if ImageChops.difference(*shots).getbbox() is None:
        return [f"{case}: the parallax did not scroll (two shots 1 s apart are the same)"]
    return []


def run_seethrough(case, golden):
    """T53 (TGMC: the xeno "Toggle Seethrough" does nothing): scenes/seethrough, the steps of seethrough_mob. The
    owner's override image of a vis_contents item (that draws the mob's render target) is at alpha 170 on plane -2.
    BYOND recorded: the mob pink (2/3 red on white), and gone with plane -2 hidden (-D HIDE_PLANE). OD took no client
    images for vis_contents items: the mob stayed solid red.
    T81: tgmc.dme, TGMC's plane chain and a KEEP_TOGETHER xeno with overlays and a vis_contents item, over a
    striped floor: a = 1 - (pixel over white - pixel over black) / 255 per part. BYOND 516 (-D NO_AO): own body
    0.667, own overlays and vis_contents item solid (1.0; the yellow overlay its own 0.502), another player's xeno
    solid. OD drew the overlays and the item into the render target, so at 0.667 (yellow 0.333), the item clipped."""
    from PIL import Image
    p = Probe("odprobe")
    odh("scene", case, 240, 260, "--od-only", "--wait", 0, "--dme", "tgmc.dme", "-D", "NO_AO", "-D", "WOUND",
        "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        deadline, item = time.time() + 5, None
        while time.time() < deadline:
            items = p.find(p.screen(), name="seethrough")  # the other xeno's item has the name too
            item = next((i for i in items if i.get("plane") == -2), items[0] if items else None)
            if item and abs(item.get("alpha", 1) - 170 / 255) < 0.02:
                break
            time.sleep(0.2)
        if not item or abs(item.get("alpha", 1) - 170 / 255) > 0.02 or item.get("plane") != -2:
            fails.append(f"{case}: the seethrough item is drawn with alpha {item and item.get('alpha')} on plane "
                         f"{item and item.get('plane')}, want 0.667 on -2 (the override image)")
        odh("shot", case, "od", "--scene")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    got = seethrough_alpha(im)
    if got is None:
        return fails + [f"{case}: no striped map found"]
    want = {("own", "body"): 0.667, ("own", "ova"): 1.0, ("own", "ova+ovb"): 1.0, ("own", "ovh"): 0.502,
            ("own", "body+ovh"): 0.835, ("other", "body"): 1.0, ("other", "ova"): 1.0, ("other", "ovh"): 0.502,
            ("wound", "body"): 1.0}
    bad = {k: round(got.get(k, -1), 3) for k, v in want.items() if abs(got.get(k, -1) - v) > 0.02}
    print(f"  {case}: " + ", ".join(f"{m} {c} {got.get((m, c), -1):.3f}" for m, c in want))
    if bad:
        fails.append(f"{case}: T81 alpha per part {bad}, want (BYOND) " + str({k: want[k] for k in bad}))
    return fails


def seethrough_alpha(im):
    """{(mob, parts): a} in a shot of scenes/seethrough tgmc.dme; the floor has 4 px black / white columns"""
    parts = {"body": (8, 8, 23, 23), "ova": (2, 2, 13, 13), "ovb": (8, 2, 19, 13), "ovh": (16, 16, 27, 27)}
    tiles = {"own": (2, 2), "other": (1, 3), "wound": (3, 2), "owound": (2, 3)}
    px = im.load()

    def cls(x, y):
        return "+".join(n for n, (x0, y0, x1, y1) in parts.items() if x0 <= x <= x1 and y0 <= y <= y1)

    origin = None
    for y in range(im.height):
        for x in range(4, im.width - 12):
            if all(px[x + i, y] == (255, 255, 255) and px[x + 4 + i, y] == (0, 0, 0) for i in range(4)) and \
               px[x - 1, y] != (255, 255, 255):
                origin = (x - 4, y)
                break
        if origin:
            break
    if not origin:
        return None
    acc = {}
    for mob, (tc, tr) in tiles.items():
        for y in range(32):
            for x in range(28):
                c = cls(x, y)
                if not c or cls(x + 4, y) != c:
                    continue
                mx = tc * 32 + x
                p1, p2 = px[origin[0] + mx, origin[1] + tr * 32 + y], px[origin[0] + mx + 4, origin[1] + tr * 32 + y]
                black, white = (p1, p2) if (mx // 4) % 2 == 0 else (p2, p1)
                acc.setdefault((mob, c), []).append(1 - sum(w - b for w, b in zip(white, black)) / 765)
    return {k: sum(v) / len(v) for k, v in acc.items()}


def run_planetinv(case, golden):
    """T47 (TGMC: the parallax flies far too fast in the TAD): the planet layer (speed 3, the fastest) is hidden
    (invisibility 101) off the main ship, in the tick its scroll starts, after the animate() calls (scenes/parallax,
    transit_planet.dme -D PLANET_LATE; BYOND recorded: no planet). OD drew it: the chained steps came after the new
    look and put the old invisibility back. No red planet pixels may be in the map."""
    from PIL import Image
    odh("scene", "parallax", 600, 600, "--od-only", "--wait", 5, "--dme", "transit_planet.dme", "-D", "PLANET_LATE",
        "--shot")
    im = Image.open(OUT / "scene_parallax_PLANET_LATE_od.png").convert("RGB")
    red = sum(1 for r, g, b in im.get_flattened_data() if r > 120 and r > 2 * g and r > 2 * b)
    return [] if red < 50 else [f"{case}: {red} red planet pixels drawn, the planet has invisibility 101"]


def run_transit(case, golden):
    """TGMC shuttle transit (T9): the parallax layers (KEEP_TOGETHER, tiled by far overlays) are moved 480 px north by
    their transform (scenes/parallax, transit_static.dme). OD built the group texture only for the part on the screen
    before the move, so most of the space showed white (no layer). The space part of the map must have no white."""
    from PIL import Image
    odh("scene", "parallax", 500, 500, "--od-only", "--wait", 3, "--dme", "transit_static.dme", "--shot")
    im = Image.open(OUT / "scene_parallax_od.png").convert("RGB")
    px = im.load()
    floor = [(x, y) for y in range(im.height) for x in range(im.width) if px[x, y] == (80, 88, 96)]
    if not floor:
        return [f"{case}: no floor found in the shot"]
    x0, y0 = min(p[0] for p in floor), min(p[1] for p in floor)
    x1, y1 = max(p[0] for p in floor), max(p[1] for p in floor)
    # The floor is the south-east quarter of the view: the space is the other three quarters
    w, h = x1 - x0 + 1, y1 - y0 + 1
    space = [(x, y) for y in range(y0 - h, y1 + 1) for x in range(x0 - w, x1 + 1) if not (x >= x0 and y >= y0)]
    white = sum(1 for x, y in space if px[x, y] == (255, 255, 255))
    share = white / max(len(space), 1)
    print(f"  {case}: white share of the space {share:.3f}")
    return [] if share < 0.01 else [f"{case}: {share:.0%} of the space is white: the parallax layer is not drawn there"]


def run_firesmoke(case, golden):
    """/tg/ fire smoke (G3, scenes/firesmoke): /particles/smoke/burning has gravity = list(0, 0.95), a list of 2. OD
    took only lists of 3, so the smoke had no gravity and stayed in a heap on the burning object; BYOND's rises about
    a tile. The live particles of each system must be 10 px or more above the atom centre on average."""
    p = Probe("odprobe")
    odh("scene", case, 320, 340, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        time.sleep(2)  # two lifespans
        systems = p.send("particles")["systems"]
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    live = [s for s in systems if s["count"] > 0]
    if len(live) < 2:
        return [f"{case}: {len(live)} particle systems with particles, the scene has 2"]
    print(f"  {case}: mean height " + ", ".join(f"{s['mean_y']:.1f}" for s in live) + " px")
    return [f"{case}: smoke at {s['mean_y']:.1f} px on average, it does not rise" for s in live if s["mean_y"] < 10]


def run_holoscan(case, golden):
    """T57 (TGMC: construction holograms cut off at the bottom, in places at the top; scenes/holoscan, BYOND
    byond.png). makeHologram masks the atom with a scanline overlay's render target, the scanline scaled to the
    atom's icon height (TGMC barricades 32x42). OD made the target the scanline's icon size (32x32): a 32x48 icon
    kept only its middle 32 rows. Each orange icon must be its whole height: 32, 48, 48 icon px."""
    from PIL import Image
    odh("scene", case, 480, 480, "--od-only", "--wait", 2, "--shot")
    found = boxes(OUT / f"scene_{case}_od.png", {"o": "#FF8000"})
    if "o" not in found:
        return [f"{case}: nothing orange drawn"]
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    px = im.load()
    left, top, right, bottom = found["o"]
    heights = []
    for x in range(left, right + 1):
        col = [y for y in range(top, bottom + 1) if px[x, y] == (255, 128, 0)]
        heights.append(len(col))
    # Three columns of icons: the tallest column of each third
    third = (right - left + 1) / 3
    tall = [max(heights[int(i * third):int((i + 1) * third)] or [0]) for i in range(3)]
    print(f"  {case}: heights {tall} px")
    fails = []
    if not (tall[1] > tall[0] * 1.4 and tall[2] > tall[0] * 1.4):
        fails.append(f"{case}: heights {tall} px, the 32x48 ones must be 1.5 times the 32x32 one")
    return fails


def run_particlecolor(case, golden):
    """T41 (TGMC: melee hits show grey smoke as from a gun; scenes/particlecolor, BYOND red). A blood splatter's
    particles get particles.color = the blood colour. OD did not use particles.color: the puffs had the icon's grey.
    Both puffs (colour set after creation, and in the type) must be red: of their pixels brighter than the floor,
    most must have red well over green."""
    from PIL import Image
    odh("scene", case, 480, 480, "--od-only", "--wait", 2, "--shot")
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    fails = []
    for name, box in (("after creation", (80, 230, 200, 360)), ("in the type", (225, 230, 345, 360))):
        region = im.crop(box)
        px = region.load()
        lit = red = 0
        for x in range(region.width):
            for y in range(region.height):
                r, g, b = px[x, y]
                if max(r, g, b) > 90:
                    lit += 1
                    red += r > g + 60
        print(f"  {case}: {name}: {lit} lit pixels, {red} red")
        if lit < 500 or red < lit * 0.8:
            fails.append(f"{case}: puff ({name}) has {red} red of {lit} lit pixels")
    return fails


def tile_grid(px, w, h, path, tiles_x=25, tiles_y=15):
    """The tile size and centre(tx, ty) -> pixel of a shot of a whole map whose floor tiles have a lighter left and
    bottom pixel row (scenes/xenofx, scenes/screech body.dmi "floor"); OD frames and BYOND window shots"""
    # An edge is lighter than the pixel left of it (columns) or under it (rows), in most of the floor
    cols = [x for x in range(1, w) if sum(px[x, y][0] - px[x - 1, y][0] >= 6 for y in range(0, h, 2)) > h / 8]
    rows = [y for y in range(h - 1) if sum(px[x, y][0] - px[x, y + 1][0] >= 6 for x in range(0, w, 2)) > w / 8]

    def chain(lines):
        """The longest run of lines a tile apart (a scaled map blurs an edge over 2 px; window frames add lines)"""
        merged = [x for i, x in enumerate(lines) if i == 0 or x - lines[i - 1] > 2]
        best = []
        for i in range(len(merged)):
            run = [merged[i]]
            for x in merged[i + 1:]:
                if 28 <= x - run[-1] <= 40:
                    run.append(x)
            if len(run) > len(best):
                best = run
        return best

    cols, rows = chain(cols), chain(rows)
    if len(cols) < min(10, tiles_x - 2) or len(rows) < min(10, tiles_y - 2):
        raise ValueError(f"{path}: no tile grid")
    size = (cols[-1] - cols[0]) / (len(cols) - 1)
    # Tile 1's left edge from the last column, the bottom edge of row 1 from the top row: an edge at the image border
    # is not found, and a window frame can add a line at the bottom
    left, bottom = cols[-1] - (tiles_x - 1) * size, rows[0] + (tiles_y - 1) * size

    def centre(tx, ty):
        return left + (tx - 1) * size + size / 2, bottom - (ty - 1) * size - size / 2

    return size, centre


def xenofx_metrics(paths, tiles_y=15):
    """Pixel counts of each effect of scenes/xenofx in shots of it (OD frames or the BYOND shot). The tile grid is
    found by the floor tiles' edge colour (70, 70, 80): their left and bottom pixel rows."""
    from PIL import Image
    m = {k: 0 for k in ("yellow", "red", "lilac", "lilac_high", "white", "near", "far", "purple_q", "purple", "below",
                        "fire_purple")}
    quads = [0, 0, 0, 0]
    for path in paths:
        im = Image.open(path).convert("RGB")
        w, h = im.size
        px = im.load()
        size, centre = tile_grid(px, w, h, path, tiles_y=tiles_y)

        def box(cx, cy, dx0, dy0, dx1, dy1):
            """Pixels from (cx+dx0, cy-dy1) to (cx+dx1, cy-dy0); dy up"""
            for y in range(max(0, int(cy - dy1)), min(h, int(cy - dy0) + 1)):
                for x in range(max(0, int(cx + dx0)), min(w, int(cx + dx1) + 1)):
                    yield x, y, px[x, y]

        t = size / 32
        for tx in (3, 6):  # Off-Guard (gun_skill debuff): red to orange on BYOND
            cx, cy = centre(tx, 12)
            for _, _, (r, g, b) in box(cx, cy, -24 * t, -24 * t, 24 * t, 24 * t):
                if (r, g, b) == (200, 40, 40):
                    continue
                if r > 180 and g > 160 and b < 100:
                    m["yellow"] += 1
                elif r > 150 and g < 140 and b < 100:
                    m["red"] += 1
        cx, cy = centre(9, 12)  # zero_form: pale lilac (index 0.3 is before the first stop), rising
        for _, y, (r, g, b) in box(cx, cy, -40 * t, 16 * t, 40 * t, 128 * t):
            if r > 80 and b >= g > 0.55 * r:
                m["lilac"] += 1
                m["lilac_high"] += (cy - y) > 64 * t
        cx, cy = centre(12, 12)  # sentinel coloured #7FFF00: its drips are green, not white
        for _, _, (r, g, b) in box(cx, cy, -40 * t, -40 * t, 48 * t, 48 * t):
            if r > 110 and abs(r - g) < 25 and abs(g - b) < 25:
                m["white"] += 1
        for tx in (18, 21):  # lying intoxicated humans: the particles stay on the body
            cx, cy = centre(tx, 12)
            for x, y, (r, g, b) in box(cx, cy, -80 * t, -40 * t, 80 * t, 100 * t):
                if g >= r + 8 and g >= b + 15:
                    m["near" if abs(x - cx) <= 40 * t and abs(y - cy) <= 40 * t else "far"] += 1
        cx, cy = centre(6, 5)  # Royal Bulwark: over the 7x7 tiles around
        for x, y, (r, g, b) in box(cx, cy, -112 * t, -112 * t, 112 * t, 112 * t):
            if r > 70 and b > 120 and g < 0.6 * b and b > r:
                m["purple"] += 1
                quads[(x > cx) + 2 * (y > cy)] += 1
        cx, cy = centre(3, 8)  # MISC-31: white squares at z -5: BYOND draws none
        for _, _, (r, g, b) in box(cx, cy, -40 * t, -40 * t, 40 * t, 40 * t):
            if min(r, g, b) > 120:
                m["below"] += 1
        cx, cy = centre(15, 4)  # red flamer fire: no purple
        for _, _, (r, g, b) in box(cx, cy, -40 * t, -48 * t, 40 * t, 80 * t):
            if r > 50 and b > 50 and b > g + 30 and r > g + 30:
                m["fire_purple"] += 1
    m["purple_q"] = min(quads)
    return m


def screech_metrics(path):
    """scenes/screech: the move of the grid lines under each flat colour square (px, + right / up), and the largest
    move of a grid line in the middle of the still shockwave (BYOND: none)"""
    from PIL import Image
    im = Image.open(path).convert("RGB")
    w, h = im.size
    px = im.load()
    size, centre = tile_grid(px, w, h, path)

    def peaks(values):
        """Mean place of each run of light pixels (a line drawn over 1-2 px)"""
        base = sorted(v for _, v in values)[len(values) // 2]
        out, run = [], []
        for at, v in values:
            if v >= base + 12:
                run.append(at)
            elif run:
                out.append(sum(run) / len(run))
                run = []
        return out

    def row_lines(y, x0, x1):
        return peaks([(x, px[x, int(y)][0]) for x in range(int(x0), int(x1))])

    def col_lines(x, y0, y1):
        return peaks([(y, px[int(x), y][0]) for y in range(int(y0), int(y1))])

    def move(found, expected):
        """Mean of found - nearest expected line"""
        d = [min((f - e for e in expected), key=abs) for f in found]
        return sum(d) / len(d) if d else None

    m = {}
    for name, (tx, ty) in (("xplus", (17, 11)), ("xhalf", (20, 11)), ("xminus", (20, 5))):
        cx, cy = centre(tx, ty)
        # Left edges of the square's two tiles and the one after it; read inside the square, 4 px from its sides
        expected = [cx - size / 2 + k * size for k in range(3)]
        found = row_lines(cy, cx - size / 2 + 4 * size / 32, cx + size * 1.5 - 4 * size / 32)
        d = move(found, expected)
        m[name] = None if d is None else -d  # a line drawn left of its place: the image moved by +red (BYOND)
    cx, cy = centre(17, 5)
    expected = [cy + size / 2 - k * size for k in range(3)]  # bottom rows of the two tiles and of the one above
    found = col_lines(cx, cy - size * 1.5 + 4 * size / 32, cy + size / 2 - 4 * size / 32)
    d = move(found, expected)
    m["yplus"] = None if d is None else -d  # drawn higher (less y) than its place: moved up
    cx, cy = centre(5, 8)  # still shockwave: its middle (radius 2.5 tiles) moves nothing
    worst = 0
    for k in (-2, -1, 0, 1, 2):
        y = cy + k * size + size / 4
        expected = [cx - size / 2 + j * size for j in range(-3, 4)]
        for f in row_lines(y, cx - 2.5 * size, cx + 2.5 * size):
            worst = max(worst, abs(min((f - e for e in expected), key=abs)))
    m["middle"] = worst
    # MISC-31: the 0.5 px square (14,3): the tile edge line in it is split over two pixels (BYOND 54/52 over a floor
    # of 40); a nearest read put it on one. Taken where the line of the square's second tile is.
    cx, cy = centre(15, 3)
    left = int(cx - size / 2)
    excess = sorted((px[x, int(cy)][0] - 40 for x in range(left - 3, left + 5)), reverse=True)
    m["half_split"] = round(excess[1] / max(1, excess[0]), 2)
    return m


def run_screech(case, golden):
    """T71 (TGMC Queen screech, scenes/screech; BYOND byond.png): the screech's shockwaves are drawn on a plane whose
    render target is the map of a displacement filter (size 10) on the game plane. BYOND moves the image by
    (value - 0.5) * 2 * size px: red 255 -> 10 px, red 192 -> 5 px, red 0 -> -10 px, green 255 -> 10 px up; the
    middle of the shockwave (its colour about 128) moves nothing. OD clamped the value so that any value off 128 moved
    it nearly the full size: red 192 moved 10 px, and the faint noise in the shockwave moved lines inside it."""
    p = Probe("odprobe")
    # 816 wide: the map is drawn 1:1 (820 scaled it by 804/800 and blurred every line a little)
    odh("scene", case, 816, 540, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted(dump_dir.glob("*.png"))
    if not frames:
        return [f"{case}: no frame filmed"]
    try:
        m = screech_metrics(frames[-1])
    except ValueError as e:
        return [f"{case}: {e}"]
    print(f"  {case}: {m}")
    fails = []
    for name, want in (("xplus", 10), ("xhalf", 5), ("xminus", -10), ("yplus", 10)):
        if m[name] is None or abs(m[name] - want) > 1.5:
            fails.append(f"{case}: {name} square moved the image {m[name]} px, BYOND {want}")
    if m["middle"] > 1.5:
        fails.append(f"{case}: lines in the middle of the shockwave moved up to {m['middle']:.1f} px, BYOND 0")
    if m["half_split"] < 0.6:
        fails.append(f"{case}: MISC-31 a 0.5 px move put the line on one pixel (second/first {m['half_split']}), "
                     f"BYOND splits it (0.86)")
    return fails


def run_radialblur(case, golden):
    """MISC-31 (TGMC Ravager rage: radial_blur_filter(0.07) on the game plane masters; scenes/radialblur, BYOND shot
    measured): BYOND blurs over -2 to +2 times size of the distance to the centre, 16 samples weighted as a triangle.
    White 4x4 dots 64 and 128 px right of the view centre: BYOND streak of the 128 dot 36 px long, peak of the 64 dot
    74 over the floor; OD with -0.5 to +0.5 times size: 13 px and 174."""
    p = Probe("odprobe")
    odh("scene", case, 816, 540, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted(dump_dir.glob("*.png"))
    if not frames:
        return [f"{case}: no frame filmed"]
    from PIL import Image
    im = Image.open(frames[-1]).convert("RGB")
    px = im.load()
    w, h = im.size
    # The 64 px dot is the brightest thing in the shot; the centre is 64 px left of its middle
    _, x64, y = max((max(px[x, y]), x, y) for y in range(h) for x in range(w // 2, w))
    row = [max(px[x, y]) for x in range(w)]
    floor = sorted(row)[len(row) // 3]
    while row[x64 + 1] >= row[x64]:
        x64 += 1
    cx = x64 - 64
    lo = hi = cx + 128
    while lo > cx + 70 and max(row[lo - 3:lo]) > floor + 6:
        lo -= 1
    while hi < w - 3 and max(row[hi:hi + 3]) > floor + 6:
        hi += 1
    m = {"streak128": hi - lo, "peak64": max(row[cx + 60:cx + 70]) - floor}
    print(f"  {case}: {m}")
    fails = []
    if not 25 <= m["streak128"] <= 48:
        fails.append(f"{case}: streak of the dot 128 px out is {m['streak128']} px long, BYOND 36")
    if m["peak64"] > 110:
        fails.append(f"{case}: the dot 64 px out keeps {m['peak64']} over the floor, BYOND 74 (spread wider)")
    return fails


def run_turfshake(case, golden):
    """T76 (TGMC Ravager rage: the floor around it does not shake; scenes/turfshake -D ONCE). TGMC's Shake() is one
    animate(pixel_x, pixel_y, ANIMATION_PARALLEL) and 49 chained steps of 0.2 ticks. On a turf OD sent each step to
    the icon of the step's end look, which no turf drew: the turfs stood still (BYOND film: 10 different pictures of
    the 3x3 turfs in 16 shots over 1 s). After verb shake, the 3x3 shaking turfs and the shaking obj beside them must
    each show 4 or more different pictures in 30 frames."""
    from PIL import Image
    p = Probe("odprobe")
    odh("scene", case, 320, 360, "--od-only", "--wait", 0, "-D", "ONCE", "--cvar", p.cvar)
    try:
        p.wait_ready()
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.command("shake")
        p.framedump(30, 30)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted(dump_dir.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    if not frames:
        return [f"{case}: no frames filmed"]
    shots = [Image.open(f).convert("RGB") for f in frames]
    try:
        size, centre = tile_grid(shots[0].load(), *shots[0].size, frames[0], tiles_x=9, tiles_y=9)
    except ValueError as e:
        return [f"{case}: {e}"]
    looks = {}
    for name, (tx, ty), half in (("turfs", (5, 5), 1.3), ("obj", (8, 5), 0.6)):
        cx, cy = centre(tx, ty)
        box = (int(cx - half * size), int(cy - half * size), int(cx + half * size), int(cy + half * size))
        looks[name] = len({im.crop(box).tobytes() for im in shots})
    print(f"  {case}: different pictures in {len(shots)} kept frames: {looks}")
    return [f"{case}: {name}: {n} different pictures while shaking, want 4 or more"
            for name, n in looks.items() if n < 4]


def run_xenofx(case, golden):
    """TGMC xeno ability particles (scenes/xenofx, the game's definitions; BYOND shot reference). T70: King
    Off-Guard's gradient list(1, "#f00", 2, "#ff0", "loop") with color 1 and color_change: OD took the numbers for
    missing colours and ran the gradient by age, so the particles went yellow, then clear; BYOND red to orange.
    zero_form (color 0.3): pale lilac, rising 3 tiles. T75: a particle holder in a #7FFF00 sentinel's vis_contents
    takes its colour (OD: white drips). T74: a lying (turned) human's particles stay on it (OD turned them about the
    middle of the 100x100 particle area: 2 to 3 tiles away). T72: Royal Bulwark's generator(GEN_SQUARE, 0, 112,
    LINEAR_RAND) fills 7x7 tiles (OD: numbers made a 0 size square, one dot). T39: fire particles had purple and black
    lines from the DMI state beside "bonfire"."""
    p = Probe("odprobe")
    odh("scene", case, 820, 540, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        t_end = time.time() + 10
        while time.time() < t_end:  # all 14 emitters have particles
            live = [s for s in p.send("particles")["systems"] if s["count"] > 0]
            if len(live) >= 14:
                break
            time.sleep(0.2)
        time.sleep(1.5)  # The bulwark and zero_form particles reach their spread: a lifespan (1.3-2 s)
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(8, 8)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted(dump_dir.glob("*.png"))
    if not frames:
        return [f"{case}: no frames filmed"]
    try:
        m = xenofx_metrics(frames)
    except ValueError as e:
        return [f"{case}: {e}"]
    print(f"  {case}: {len(frames)} frames: {m}")
    n = len(frames)
    fails = []
    if m["red"] < 10 * n or m["yellow"] > 0.1 * (m["red"] + m["yellow"]):
        fails.append(f"{case}: T70 Off-Guard: {m['yellow']} yellow, {m['red']} red/orange px, want red/orange only")
    if m["lilac"] < 20 * n or m["lilac_high"] < 5 * n:
        fails.append(f"{case}: zero_form: {m['lilac']} pale lilac px, {m['lilac_high']} 2 tiles up, want many")
    if m["white"] > n:
        fails.append(f"{case}: T75 sentinel: {m['white']} white px near it, want its green")
    if m["near"] < 10 * n or m["far"] > 0.2 * (m["near"] + m["far"]):
        fails.append(f"{case}: T74 lying: {m['near']} green px on the bodies, {m['far']} away, want on them")
    if m["purple"] < 100 * n or m["purple_q"] < 0.1 * m["purple"]:
        fails.append(f"{case}: T72 bulwark: {m['purple']} purple px, {m['purple_q']} in the emptiest quarter")
    if m["fire_purple"] > n:
        fails.append(f"{case}: T39 fire: {m['fire_purple']} purple px in the red fire")
    # MISC-31: scaled and turned particles are bilinear and fainter on BYOND (BYOND film, 16 frames: bulwark purple
    # 484, lying toxin green 250 px a frame; OD with nearest sampling 1272 and 486)
    if m["purple"] > 726 * n:
        fails.append(f"{case}: MISC-31 bulwark: {m['purple'] / n:.0f} purple px a frame, BYOND 484")
    if m["near"] > 375 * n:
        fails.append(f"{case}: MISC-31 toxin: {m['near'] / n:.0f} green px a frame on the lying bodies, BYOND 250")
    if m["below"] > n:
        fails.append(f"{case}: MISC-31 particles at z -5 drawn ({m['below']} white px), BYOND draws none")
    return fails


def conqueror_grid(path):
    """tile_grid of one frame (the same for all frames of a film)"""
    from PIL import Image
    im = Image.open(path).convert("RGB")
    return tile_grid(im.load(), *im.size, path)


def conqueror_aura(path, grid=None):
    """scenes/conqueror: violet px of the test aura at (24,10) (no mob; px -24..64 right, -8..60 up of the tile's
    bottom-left corner), and the frame (0-7, None if absent) of the phase.dmi objs: looping at (25,1), play-once
    at (25,3)"""
    from PIL import Image
    im = Image.open(path).convert("RGB")
    w, h = im.size
    px = im.load()
    size, centre = grid or tile_grid(px, w, h, path)
    t = size / 32
    cx, cy = centre(24, 10)
    ox, oy = cx - 16 * t, cy + 16 * t
    n = 0
    for y in range(int(oy - 60 * t), int(oy + 8 * t)):
        for x in range(int(ox - 24 * t), min(w, int(ox + 64 * t))):
            r, g, b = px[x, y]
            n += b > g + 20 and r > g + 5

    def phase(ty):
        r, g, b = px[centre(25, ty)]
        return round(r / 30) - 1 if g > 150 and b < 100 else None

    # Obliteration warning around (13,7): violet px, each second px of each second row
    cx, cy = centre(13, 7)
    ox, oy = cx - 16 * t, cy + 16 * t
    violet = 0
    for y in range(int(oy - 112 * t), int(oy + 80 * t), 2):
        for x in range(int(ox - 80 * t), int(ox + 112 * t), 2):
            r, g, b = px[x, y]
            violet += b > g + 25 and r > g + 10

    def count(tx, ty, test):
        cx, cy = centre(tx, ty)
        ox, oy = cx - 16 * t, cy + 16 * t
        return sum(test(*px[x, y]) for y in range(int(oy - 72 * t), int(oy + 8 * t))
                   for x in range(int(ox - 28 * t), int(ox + 60 * t)))

    # Outline filters: magenta 1 px at (5,10), translucent green 4 px at (9,10)
    magenta = count(5, 10, lambda r, g, b: r > 120 and b > 120 and g < 80)
    green = count(9, 10, lambda r, g, b: g > r + 40 and g > b + 30)
    return n, phase(1), phase(3), violet, magenta, green


def phase_starts(frames):
    """The first frame of each run of a phase obj that was absent before it"""
    return [k for prev, k in zip(frames, frames[1:]) if prev is None and k is not None]


def smoke_ink(path, grid=None):
    """scenes/debris -D SMOKETEST: the light ink (sum of rgb above the floor tile pattern) of the still smoke
    particle drawn bilinear (scale 1.01, at (20,14)) and of the plain one (scale 1, at (23,14))"""
    from PIL import Image
    im = Image.open(path).convert("RGB")
    w, h = im.size
    px = im.load()
    size, centre = grid or tile_grid(px, w, h, path)
    t = size / 32
    fx, fy = centre(5, 1)
    fx, fy = fx - 16 * t, fy - 16 * t  # floor tile (5,1), top-left corner

    def ink(tx, ty):
        cx, cy = centre(tx, ty)
        total = 0
        for y in range(int(cy - 48 * t), int(cy + 48 * t)):
            for x in range(int(cx - 48 * t), int(cx + 48 * t)):
                f = px[int(fx + (x - fx) % size), int(fy + (y - fy) % size)]
                total += max(0, sum(px[x, y]) - sum(f))
        return total

    return ink(20, 14), ink(23, 14)


def run_debris(case, golden):
    """T79 (TGMC bullet impact smoke, /particles/impact_smoke: 96x96 light grey smoke, alpha about 0.33, scale 0.1
    growing): a scaled particle is drawn bilinear from a copy of its frame. OD made the copy premultiplied and drew
    it with the straight blend: alpha squared, the smoke 2 to 3.6 times too faint (scenes/debris -D SMOKETEST films:
    ink as the game 3.1k a frame, BYOND 11.3k; scale 1 drifting 80k, BYOND 150k). BYOND draws a soft texel with its
    own alpha. Still particles: ink of the bilinear one (scale 1.01) to the plain one (scale 1): BYOND shot 0.90, OD before 0.35."""
    p = Probe("odprobe")
    odh("scene", "debris", 816, 540, "--od-only", "--wait", 0, "-D", "SMOKETEST", "--cvar", p.cvar)
    try:
        p.wait_ready()
        t_end = time.time() + 10
        while time.time() < t_end and sum(s["count"] > 0 for s in p.send("particles")["systems"]) < 8:
            time.sleep(0.2)
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted(dump_dir.glob("*.png"))
    if not frames:
        return [f"{case}: no frame filmed"]
    try:
        scaled, plain = smoke_ink(frames[-1])
    except ValueError as e:
        return [f"{case}: {e}"]
    ratio = scaled / max(1, plain)
    print(f"  {case}: still smoke ink bilinear {scaled}, plain {plain}, ratio {ratio:.2f}")
    if not 0.7 <= ratio <= 1.1:
        return [f"{case}: a scaled smoke particle has {ratio:.2f} of the ink of a plain one, BYOND 0.90"]
    return []


def run_conqueror(case, golden):
    """T78 (TGMC Conqueror's Will aura, scenes/conqueror): the aura is /particles with the mob's sprite as icon_state;
    each turn of the mob sets a new icon_state. BYOND keeps the live particles with their old image (they fade over
    their 0.3 s life), so the aura never goes out (BYOND films: 697 or more violet px, mean 1000-1064, a frame at the test aura, which
    turns west / north each 0.5 s). OD made a new simulation for the new values: all particles went at once, then
    nothing for 0.1 s (0 px) at each turn.
    T78 Domination: BYOND runs a looping icon state of a new obj on one clock for all atoms (an obj made each 0.7 s
    with an 8-frame state of 0.1 s frames showed first frames 6 5 5 3 2 and 2 1 0, film; also with a new colour
    each time); a play-once state starts at frame 0 (0 0 0). OD started each new obj at frame 0: TGMC's Domination
    and its reappearance (looping states) did not match BYOND's frames.
    T78 Obliteration: the warning (160x160) is in the vis_contents of the KEEP_TOGETHER mob, whose render_target is
    its ref (TGMC's emissive blocker). OD drew a drawn render target at the main icon's size, so the map showed the
    mob's group cut to 64x64 (BYOND film: 34011 violet px at the peak; OD 4381).
    T78 outlines (transfer plasma: outline 1 #B800B8; overheal: outline 4 #60ce6f60) on such a mob: OD drew the
    filters again on the map copy of the render target (doubled), and a filtered icon in an icon-sized target was
    cut. BYOND film: magenta 295 px, green 1290 px; OD before 745 and 2836."""
    p = Probe("odprobe")
    odh("scene", case, 816, 540, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        t_end = time.time() + 10
        while time.time() < t_end and not any(s["count"] > 0 for s in p.send("particles")["systems"]):
            time.sleep(0.2)
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(200, 200)  # 1.7 s at about 120 frames a second: three turns, two or three phase objs
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted(dump_dir.glob("*.png"))
    if len(frames) < 20:
        return [f"{case}: {len(frames)} frames filmed"]
    try:
        grid = conqueror_grid(frames[0])
        rows = [conqueror_aura(f, grid) for f in frames]
    except ValueError as e:
        return [f"{case}: {e}"]
    counts = [r[0] for r in rows]
    loops, onces = phase_starts([r[1] for r in rows]), phase_starts([r[2] for r in rows])
    print(f"  {case}: {len(frames)} frames, aura violet px min {min(counts)} mean {sum(counts) / len(counts):.0f}; "
          f"first frames of new objs: looping {loops}, play-once {onces}")
    fails = []
    if min(counts) < 400:
        fails.append(f"{case}: the aura went down to {min(counts)} violet px at a turn, BYOND 697 or more")
    if len(loops) < 2 or not any(loops):
        fails.append(f"{case}: new objs with a looping state start at frames {loops}, BYOND at the shared clock's "
                     f"(one less each 0.7 s)")
    if not onces or any(onces):
        fails.append(f"{case}: new objs with a play-once state start at frames {onces}, BYOND at 0")
    magenta = sorted(r[4] for r in rows)[len(rows) // 2]
    green = sorted(r[5] for r in rows)[len(rows) // 2]
    print(f"  {case}: outlines: magenta {magenta} px, green {green} px")
    if not 220 <= magenta <= 370:
        fails.append(f"{case}: outline 1 on a xeno with a render_target: {magenta} magenta px, BYOND 295")
    if not 1000 <= green <= 1600:
        fails.append(f"{case}: outline 4 #60ce6f60 on a xeno with a render_target: {green} green px, BYOND 1290")
    peak = max(r[3] for r in rows)
    print(f"  {case}: Obliteration warning: up to {peak} violet px (of each 4)")
    if peak < 4000:
        fails.append(f"{case}: Obliteration warning cut to {peak} violet px (of each 4), BYOND about 8500 (the whole "
                     f"circle)")
    return fails


def run_holdframes(case, golden):
    """PERF-6: a map frame that cannot differ from the last drawn one is not drawn again; the last image is shown.
    (a) A still map (scenes/holdframes): map frames drawn in full in 1 s from the probe's status, at most 2 (one a
    second at least) of 30 or more shown; before, every frame was drawn. A pick after the hold still finds the atom
    (the mouse map of the last drawn frame stays). (b) Each kind of change shows: verb go makes one change of each
    kind, each on its own tiles, 0.1 s apart, while the client films the window (framedump); the different pictures
    in each change's place are counted: a screen object, maptext, a plane master, animate(), a glide, an icon_state
    animation, particles, and a mouse-over (MouseEntered sets a colour). With every frame held (a test build) all 8
    failed. (c) PERF-7: one white frame under three colour matrices and an alpha shows red, green, blue and 50% grey,
    left to right: the coloured image of a frame is shared only by the same matrix (with the matrix left out of the
    key, all showed red)."""
    from PIL import Image
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 320, 320, "--od-only", "--wait", 0, "--cvar", p.cvar)
    errors = []
    try:
        s = p.wait_ready()
        rects = {}
        for name in ("box", "text", "planed", "anim", "walker", "blink", "sparks", "hover", "tint red"):
            got = [x for x in p.find(s, name=name) if x["w"] and not x["maptext"]]
            if not got:
                return [f"{case}: {name} is not in the probe screen dump"]
            rects[name] = got[0]

        # (a) Wait for the first held frame (the screen dump drew one in full), then count for 1 s
        a = p.send("status")
        deadline = time.time() + 3
        while time.time() < deadline and p.send("status")["frames_held"] == a["frames_held"]:
            time.sleep(0.05)
        a, t0 = p.send("status"), time.time()
        while time.time() - t0 < 1:  # a fixed span: the count of frames in it is the measure
            time.sleep(0.1)
        b = p.send("status")
        shown, drawn = b["frames"] - a["frames"], b["frames_rendered"] - a["frames_rendered"]
        print(f"  {case}: still map: {shown} frames shown, {drawn} drawn in full in {time.time() - t0:.1f} s")
        if shown < 30 or drawn > 2:
            errors.append(f"{case}: still map: {drawn} of {shown} frames drawn in full in 1 s, want 2 or less")
        r = rects["anim"]
        got = p.pick(r["x"] + r["w"] / 2, r["y"] + r["h"] / 2).get("name")
        if got != "anim":
            errors.append(f"{case}: pick after the hold gave {got}, want anim")

        # (b) Film while the changes come. The mouse-over goes first: its MouseEntered() sets the colour 1 s later.
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        r = rects["hover"]
        p.hover(r["x"] + r["w"] / 2, r["y"] + r["h"] / 2)
        p.command("go")
        dump = p.framedump(180, 180)
        frames = sorted(dump_dir.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
        if not frames:
            return errors + [f"{case}: no frames filmed"]
        shots = [Image.open(f).convert("RGB") for f in frames]

        # (c) Tints in the first frame; they also give the place and scale of probe rects in the film
        found = {}
        for (x, y), c in zip(((x, y) for y in range(shots[0].height) for x in range(shots[0].width)),
                             shots[0].getdata()):
            for name, want in (("red", (255, 0, 0)), ("green", (0, 255, 0)), ("blue", (0, 0, 255)),
                               ("half", (160, 160, 160))):
                if max(abs(u - v) for u, v in zip(c, want)) <= 3:
                    n, x0, y0 = found.get(name, (0, x, y))
                    found[name] = (n + 1, min(x0, x), min(y0, y))
        print(f"  {case}: tints (pixels, left x, top y): {found}")
        lefts = [found.get(n, (0, -1, 0))[1] for n in ("red", "green", "blue", "half")]
        if any(found.get(n, (0,))[0] < 1000 for n in ("red", "green", "blue", "half")) or lefts != sorted(lefts):
            return errors + [f"{case}: tinted icons (pixels, left x, top y) {found}, want red, green, blue and 50% "
                             f"white, each 1000 px or more, left to right"]
        red = rects["tint red"]
        scale = found["red"][0] ** 0.5 / red["w"]
        dx, dy = found["red"][1] - red["x"] * scale, found["red"][2] - red["y"] * scale

        def region(name, left=0, right=0, down=0, up=0):
            """The sprite's place in the film, 6 px in from each side (the probe rect and the film differ by a few px)"""
            q = rects[name]
            return (int(dx + (q["x"] - left) * scale) + 6, int(dy + (q["y"] - up) * scale) + 6,
                    int(dx + (q["x"] + q["w"] + right) * scale) - 6, int(dy + (q["y"] + q["h"] + down) * scale) - 6)

        steps = (("screen object", region("box"), 2), ("maptext", region("text"), 2),
                 ("plane master", region("planed"), 2), ("animate", region("anim", right=16), 4),
                 ("glide", region("walker", right=32), 3), ("icon_state animation", region("blink"), 4),
                 ("particles", region("sparks", left=32, right=32, down=16, up=48), 4),
                 ("mouse-over", region("hover"), 2))
        for what, box, want in steps:
            looks, last = 0, None
            for im in shots:
                crop = im.crop(box).tobytes()
                if crop != last:
                    looks += 1
                    last = crop
            print(f"  {case}: {what}: {looks} pictures in {len(shots)} filmed frames (place {box})")
            if looks < want:
                errors.append(f"{case}: {what}: {looks} different pictures in its place, want {want} or more "
                              f"({len(shots)} frames filmed in {float(dump.get('ms', 0)):.0f} ms)")
        if errors:  # The last frame with the places looked at
            from PIL import ImageDraw
            last = shots[-1].copy()
            for _, box, _ in steps:
                ImageDraw.Draw(last).rectangle(box, outline=(255, 255, 0))
            last.save(OUT / f"{case}_places.png")
            errors.append(f"{case}: places looked at: {OUT / f'{case}_places.png'}")
    except ProbeError as e:
        errors.append(f"{case}: probe: {e}")
    return errors


def run_fpscap(case, golden):
    """The client draws at BYOND's rate (scenes/fpscap, world.fps 20). client.fps 0 is the world's fps: OD drew
    uncapped (the display's rate, 145-240). client.tick_lag is 10 / client.fps; OD did not know it, so Goonstation,
    which sets only tick_lag (0.25 = 40 fps), drew at the display's rate. Map frames a second from the probe's frame
    count over 2 s, within 15%, and the DM values as read back (world.log FPSVARS)."""
    p = Probe("odprobe")
    odh("scene", case, 320, 320, "--od-only", "--wait", 0, "--cvar", p.cvar, "--cvar", "display.vsync=false")
    errors = []

    def rate():
        a = p.send("status")["frames"]
        t = time.time()
        time.sleep(2)
        return (p.send("status")["frames"] - a) / (time.time() - t)

    def last_vars():
        lines = [ln for ln in server_log().read_text("utf-8", "replace").splitlines() if "FPSVARS" in ln]
        return lines[-1].split("FPSVARS", 1)[1].strip() if lines else ""

    try:
        p.wait_ready()
        time.sleep(1)
        steps = ((None, 20, "login fps=0 tick_lag=0"), ("set-fps 40", 40, "fps=40 tick_lag=0.25"),
                 ("set-tick-lag 0.5", 20, "fps=20 tick_lag=0.5"), ("set-tick-lag 0.25", 40, "fps=40 tick_lag=0.25"),
                 ("set-fps 0", 20, "fps=0 tick_lag=0"))
        for command, want, vars_want in steps:
            if command:
                p.command(command)
                time.sleep(0.5)
            got = rate()
            dm = last_vars()
            print(f"  {case}: {command or 'login'}: {got:.1f} frames/s, DM {dm}")
            if abs(got - want) > want * 0.15:
                errors.append(f"{case}: after {command or 'login'}: {got:.1f} frames/s, want {want}")
            if dm != vars_want:
                errors.append(f"{case}: after {command or 'login'}: DM reads '{dm}', want '{vars_want}'")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return errors


def run_sharedparticles(case, golden):
    """T59: atoms that share one /particles datum (scenes/sharedparticles). BYOND (byond.png) runs a simulation for
    each atom, also on a shared datum. OD ran one for each atom too: 300 flamer fire tiles were 300 simulations. Now
    a datum on many atoms gets a pool of opendream.particle_pool (8) simulations, and emitters with no randomness, the
    same values and the same start share one. -D MANY: 23 atoms on the shared datum and 2 with their own: at most
    8 + 2 simulations. -D MANY -D NORAND: all 25 the same by construction: 1 simulation."""
    p = Probe("odprobe")
    errors = []
    for defines, most in ((["-D", "MANY"], 10), (["-D", "MANY", "-D", "NORAND"], 1)):
        odh("scene", case, 480, 480, "--od-only", "--wait", 0, *defines, "--cvar", p.cvar)
        try:
            p.wait_ready()
            got = {}
            t_end = time.time() + 10
            while time.time() < t_end:
                got = p.send("particles")
                if len(got["systems"]) >= 25:
                    break
                time.sleep(0.2)
        except ProbeError as e:
            return [f"{case}: probe: {e}"]
        emitters, sims = len(got.get("systems", [])), got.get("simulations", -1)
        print(f"  {case} {' '.join(defines[1::2])}: {emitters} emitters, {sims} simulations")
        if emitters != 25:
            errors.append(f"{case} {defines}: {emitters} emitters, the scene has 25")
        elif sims > most or sims < 1:
            errors.append(f"{case} {defines}: {sims} simulations for 25 emitters, want 1 to {most}")
    return errors


def run_pixelparallel(case, golden):
    """Two animate() calls in one tick with ANIMATION_PARALLEL | ANIMATION_CONTINUE, one of pixel_x and one of
    pixel_y (scenes/projectile -D CHAIN, every 3 s). BYOND (film) runs both at once: the dot goes up and right. OD
    kept pixel_x and pixel_y as one animated var, so the pixel_y step took pixel_x to its end at once and the dot went
    only up. The dot must be seen between both ends of x and y at the same time."""
    p = Probe("odprobe")
    odh("scene", "projectile", 480, 480, "--od-only", "--wait", 0, "-D", "CHAIN", "--cvar", p.cvar)
    pts = []
    try:
        p.wait_ready()
        t_end = time.time() + 3.5
        while time.time() < t_end:
            for s in p.screen()["sprites"]:
                if s.get("icon_state") == "bullet":
                    pts.append((s["x"], s["y"]))
            time.sleep(0.01)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    if not pts:
        return [f"{case}: no dot seen"]
    xs, ys = [x for x, _ in pts], [y for _, y in pts]
    if max(xs) - min(xs) < 48 or max(ys) - min(ys) < 48:
        return [f"{case}: the dot did not move 64 px both ways (x {min(xs)}..{max(xs)}, y {min(ys)}..{max(ys)})"]
    both = [1 for x, y in pts if min(xs) + 8 < x < max(xs) - 8 and min(ys) + 8 < y < max(ys) - 8]
    print(f"  {case}: {len(both)} of {len(pts)} samples on the way in x and y at once")
    return [] if len(both) >= 3 else [f"{case}: the dot moved one way at a time ({len(both)} samples between both ends)"]


def run_projectile(case, golden):
    """/tg/ projectiles (G12, scenes/projectile): animate_movement = NO_STEPS; each tick the bullet steps a tile, sets
    pixel_x/y back by a tile and animates to its place. OD glided the step (it had no animate_movement), so the
    bullet was drawn up to a tile behind on one axis: it zigzagged 30-40 px off its line. BYOND (film, measure.py)
    keeps it within 1 px of the line. Each bullet seen in 2 s must stay within 4 px.
    MISC-34: in a tick that crosses two tiles the scene calls animate() three times; all run at once. The client drew
    the step that ended last at its end: the first call's end, which has the offsets of the tile before, so the bullet
    stood 28-30 px off its line for the rest of the tick. It shows only in some frames: probe screen samples caught
    it in about half the runs. Probe "track ... xy" gives each drawn frame: before the fix every 2 s film had it."""
    stats = scene_module("projectile", "probe_paths").stats
    p = Probe("odprobe")
    odh("scene", case, 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        old = p.timeout
        p.timeout = 12
        rows = p.send("track", "bullet", 2000, "xy")["rows"]
        p.timeout = old
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    paths = {}
    for row in rows:
        for nid, wx, wy, px, py in row[1:]:
            pts = paths.setdefault(nid, [])
            c = (wx * 32 + px, wy * 32 + py)
            if not pts or pts[-1][1:] != c:
                pts.append((row[0], *c))
    res = [stats(pts) for pts in paths.values() if len(pts) >= 4]
    if len(res) < 3:
        return [f"{case}: saw {len(res)} bullet flights, the scene fires 2 a second"]
    worst = max(r["max_off_line"] for r in res)
    back = sum(r["steps_back"] for r in res)
    print(f"  {case}: {len(res)} flights, largest distance from the line {worst} px, steps back {back}")
    fails = []
    if worst > 4:
        fails.append(f"{case}: a bullet went {worst} px off its line (BYOND 1)")
    if back:
        fails.append(f"{case}: bullets went back {back} times")
    return fails


def run_projectileeven(case, golden):
    """How smoothly /tg/ projectiles fly (scenes/projectile -D EVEN, client.fps 100). Each tick the bullet is animated 20 px
    over one tick. It must not arrive early and then stand still until the next tick. In BYOND the first frame is one
    frame into the animation. Times come from the frame clock, so slow frames don't matter."""
    import math
    p = Probe("odprobe", timeout=20)
    odh("scene", "projectile", 480, 480, "--od-only", "--wait", 0, "-D", "EVEN", "--cvar", p.cvar)
    try:
        p.wait_ready()
        r = p.send("track", "bullet", 7000, "xy")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    flights = {}
    for row, t in zip(r["rows"], r["times"]):
        for nid, wx, wy, px, py in row[1:]:
            flights.setdefault(nid, []).append((t[2], wx * 32 + px, wy * 32 + py))
    still = total = seen = 0
    for pts in flights.values():
        # Skip the first and last tick, and fast bullets because they cross tiles within a tick
        pts = [q for q in pts if pts[0][0] + 100 < q[0] < pts[-1][0] - 100]
        if len(pts) < 20 or math.hypot(pts[-1][1] - pts[0][1], pts[-1][2] - pts[0][2]) / (pts[-1][0] - pts[0][0]) > 0.55:
            continue
        seen += 1
        at = pts[0]
        for q in pts[1:]:
            if q[1:] != at[1:]:
                total += q[0] - at[0]
                # A frame takes 10 ms at 100 fps, so anything over two frames is a stop
                still += max(0, q[0] - at[0] - 20)
                at = q
    if seen < 2:
        return [f"{case}: saw {seen} slow flights, want 2"]
    share = still / total
    print(f"  {case}: {seen} flights, stood still {share:.0%} of the time")
    return [f"{case}: the bullets stood still {share:.0%} of the time, want under 15%"] if share > 0.15 else []


def run_turfeye(case, golden):
    """client.eye can be a turf (scenes/turfeye; TGMC reset_perspective(turf)). OD threw and kept the view on the
    mob, so the walking mob stayed in the middle of the screen."""
    p = Probe("odprobe")
    odh("scene", case, 400, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    xs = set()
    try:
        p.wait_ready()
        t_end = time.time() + 1.5
        while time.time() < t_end:
            for s in p.screen()["sprites"]:
                if s.get("icon_state") == "white" and not s.get("screen"):
                    xs.add(round(s["x"]))
            time.sleep(0.05)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return [] if len(xs) >= 3 else [f"{case}: the mob did not move on the screen (x {sorted(xs)}): the eye followed it"]


def run_browsepopup(case, golden):
    """A browse() popup's title bar (scenes/browsepopup): the page's title (empty when the page has none)
    and a close button with room around its mark. The bar had no title, and the close button was a small grey box
    with the mark against its edges."""
    p = Probe("odprobe")
    odh("scene", case, 700, 500, "--od-only", "--wait", 0, "--cvar", p.cvar)
    pops = {}
    try:
        p.wait_ready()
        end = time.time() + 6
        while time.time() < end:
            pops = {x["name"]: x for x in p.popups()}
            if (pops.get("popone", {}).get("title") == "Popup title" and "poptwo" in pops
                    and pops.get("popthree", {}).get("title", "").startswith("Captain")):
                break
            time.sleep(0.1)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    fails = []
    one, two = pops.get("popone"), pops.get("poptwo")
    if not one or not two:
        return [f"{case}: popups {sorted(pops)}, want popone and poptwo"]
    if one["title"] != "Popup title":
        fails.append(f"{case}: popone title '{one['title']}', want the page's title 'Popup title'")
    if two["title"] != "":
        fails.append(f"{case}: poptwo title '{two['title']}', want none (the page has no title)")
    # Room around the mark: at least 8 px each side and 4 px above and below
    if not (float(one["close_w"]) - float(one["mark_w"]) >= 16 and float(one["close_h"]) - float(one["mark_h"]) >= 8
            and float(one["mark_w"]) > 0):
        fails.append(f"{case}: close button {one['close_w']}x{one['close_h']} with a {one['mark_w']}x{one['mark_h']} mark: no room around it")
    if float(two["close_w"]) != 0:
        fails.append(f"{case}: poptwo has a close button (can_close=0)")
    # A title wider than the bar is cut and ends with "...", as Windows does (TGMC View Variables). OD cut it in the
    # middle of a letter at the close button.
    three = pops.get("popthree") or {}
    full, shown = three.get("title") or "", three.get("title_shown") or ""
    if not (shown.endswith("...") and full.startswith(shown[:-3]) and 10 < len(shown) < len(full)):
        fails.append(f"{case}: popthree long title drawn as {shown!r}, want the start of {full!r} ending with '...'")
    if one.get("title_shown") != "Popup title":
        fails.append(f"{case}: popone short title drawn as {one.get('title_shown')!r}, want 'Popup title'")
    fails += browsepopup_places(case, p)
    # A popup goes with its server: on the next server the client must have none (they stayed, on top of the map)
    try:
        odh("scene", "loginmob", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
        p.wait_ready()
        left = sorted(x["name"] for x in p.popups())
        if left:
            fails.append(f"{case}: popups {left} are still open on the next server")
    except ProbeError as e:
        fails.append(f"{case}: probe on the next server: {e}")
    return fails


def browsepopup_places(case, p):
    """MISC-23: a click in a popup under another brings it to the front, as a click on a Windows window (the page
    took the press, so the window never saw it). MISC-20: a popup put off the game window by a winset pos keeps its
    top and 64 px across in the game window, so it can be dragged back."""
    fails = []

    def pops():
        return {x["name"]: x for x in p.popups()}

    def place(name, x, y):
        """winset pos, then the popup when its place changed (3 s at most)"""
        before = pops().get(name, {})
        p.command(f".winset {name}.pos={x},{y}")
        end = time.time() + 3
        while time.time() < end:
            got = pops().get(name, {})
            if (got.get("x"), got.get("y")) != (before.get("x"), before.get("y")):
                return got
            time.sleep(0.05)
        return pops().get(name, {})

    try:
        place("poptwo", 400, 10)
        place("popone", 40, 40)
        place("popthree", 140, 100)
        # Points not under another popup: popone's top left, popthree's lower right part (browser pixels)
        for name, x, y in (("popone", 20, 20), ("popthree", 250, 150), ("popone", 20, 20)):
            p.send("mouseat", name, x, y, "left")
            end = time.time() + 2
            while time.time() < end and not pops().get(name, {}).get("front"):
                time.sleep(0.05)
            front = [n for n, v in pops().items() if v.get("front")]
            if front != [name]:
                fails.append(f"{case}: MISC-23: after a click in {name}, in front: {front}")

        for name, x, y in (("popthree", 5000, 4000), ("popone", -3000, -2000)):
            got = place(name, x, y)
            room_w, room_h = got.get("room_w", 0), got.get("room_h", 0)
            if not (got.get("y", -1) >= 0 and got["y"] + 30 <= room_h and got["x"] + 60 <= room_w
                    and got["x"] + got["w"] >= 60):
                fails.append(f"{case}: MISC-20: pos={x},{y} put {name} at {got.get('x')},{got.get('y')} "
                             f"({got.get('w')}x{got.get('h')}) in a {room_w}x{room_h} game window: not reachable")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails + browsepopup_order(case, p) + browsepopup_pool(case, p)


def browsepopup_pool(case, p):
    """WEB-35: TGUI keeps its windows hidden and shows one again by winset for the next UI (tgui_alert from the VV
    window). A window made visible, or given focus by winset, comes to the front, as BYOND (Windows shows a window
    activated). OD put it under any popup that browse() had opened after the hidden window's first page. Checked by
    the probe's front flag and by a pixel of the overlap in the client's own frame."""
    from PIL import Image
    fails = []

    def pops():
        return {x["name"]: x for x in p.popups()}

    def wait(test, secs=5):
        end = time.time() + secs
        while time.time() < end:
            got = pops()
            if test(got):
                return got
            time.sleep(0.05)
        return pops()

    def shown(name):
        return lambda g: g.get(name, {}).get("visible")

    def front_and_pixel(step, want):
        got = wait(lambda g: g.get(want, {}).get("front"), 2)
        front = [n for n in ("zpool", "zvv") if got.get(n, {}).get("front")]
        a, b = got.get("zpool", {}), got.get("zvv", {})
        # A point in both: zpool's lower right part, inside zvv's page
        x, y = a.get("x", 0) + a.get("w", 0) - 20, a.get("y", 0) + a.get("h", 0) - 20
        inside = b.get("x", 0) < x < b.get("x", 0) + b.get("w", 0) and b.get("y", 0) + 30 < y < b.get("y", 0) + b.get("h", 0)
        res = p.send("winshot", "")
        with Image.open(p.dir / res["file"]) as im:
            px = im.convert("RGB").getpixel((x, y))
        top = "zpool" if px[1] > px[0] + 15 and px[1] > px[2] + 15 else "zvv"
        print(f"  {case}: WEB-35 {step}: in front {front}, pixel at {x},{y} {px} ({top}); overlap {inside}")
        if front != [want] or top != want or not inside:
            fails.append(f"{case}: WEB-35 {step}: in front {front}, overlap pixel {px} from {top} (overlap {inside}), "
                         f"want {want}")

    try:
        p.command("zpoolmake")
        wait(shown("zpool"))
        p.command(".winset zpool.pos=60,60")
        p.command("zpoolhide")
        wait(lambda g: not g.get("zpool", {}).get("visible"))
        p.command("zvv")
        wait(shown("zvv"))
        p.command(".winset zvv.pos=150,110")
        time.sleep(0.3)
        p.command("zpoolshow")  # The server shows the kept window, as TGUI's next UI
        wait(shown("zpool"))
        front_and_pixel("shown by winset", "zpool")
        p.send("mouseat", "zvv", 200, 150, "left")  # zvv's lower right: not under zpool
        wait(lambda g: g.get("zvv", {}).get("front"), 2)
        p.command(".winset zpool.focus=true")
        front_and_pixel("focus by winset", "zpool")
        p.command("zpoolclose")
    except ProbeError as e:
        fails.append(f"{case}: WEB-35: probe: {e}")
    return fails


def browsepopup_order(case, p, rounds=4):
    """TG-34: verb zorder opens two popups in one go, the first with a slower page. BYOND puts each popup in front
    at its browse(): the second must be on top. OD showed a popup when its page had loaded, so the slow one came
    over (playerpanel: the white players page over the dark opts page, now and then)."""
    fails = []
    try:
        for n in range(rounds):
            shows = {x["name"]: x.get("shows", 0) for x in p.popups()}
            p.command(f"zorder {n}")
            end = time.time() + 5
            pops = {}
            while time.time() < end:
                pops = {x["name"]: x for x in p.popups()}
                if all(pops.get(k, {}).get("shows", 0) > shows.get(k, 0) for k in ("zslow", "zfast")):
                    break
                time.sleep(0.05)
            front = [k for k in ("zslow", "zfast") if pops.get(k, {}).get("front")]
            if front != ["zfast"]:
                fails.append(f"{case}: TG-34 round {n}: in front {front}, want zfast (browse() order)")
            p.command("zclose")
    except ProbeError as e:
        fails.append(f"{case}: TG-34 order: probe: {e}")
    return fails


def run_visturf(case, golden):
    """A turf in vis_contents (TGMC's open space shows the level below so): BYOND draws the turf and what is on it at
    the holder's place, each on its own plane. OD did not support turfs in vis_contents and drew nothing there."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        time.sleep(1)
        sprites = p.screen()["sprites"]
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    mob = next((s for s in sprites if s["icon_state"] == "mob"), None)
    if mob is None:
        return [f"{case}: no player sprite"]
    fails = []
    for state, plane in (("below", -5), ("crate", -4)):
        got = [s for s in sprites if s["icon_state"] == state]
        if not got:
            fails.append(f"{case}: {state} from the level below not drawn in the hole")
            continue
        s = got[0]
        if (round(s["x"] - mob["x"]), round(s["y"] - mob["y"])) != (32, 0) or s["plane"] != plane:
            fails.append(f"{case}: {state} at {s['x'] - mob['x']:.0f},{s['y'] - mob['y']:.0f} from the player on "
                         f"plane {s['plane']}, BYOND 32,0 on plane {plane}")
    return fails


def run_zsight(case, golden):
    """An opaque object on the level below a hole does not block sight on the level above (scenes/zsight). After a
    z change OD took the entities for sight from the old level: a TGMC hatch below an open space hid all behind it."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        time.sleep(1.5)
        rows = p.tiles()["rows"]
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    eye_row = next((r for r in rows if "@" in r), None)
    if eye_row is None:
        return [f"{case}: no eye in tile rows {rows}"]
    east = eye_row[eye_row.index("@") + 1:eye_row.index("@") + 3]
    return [] if east == ".." else [f"{case}: tiles east of the player {east!r}, want '..' (rows {rows}, opaque {p.tiles().get("opaque")})"]


def run_easing(case, golden):
    """Each easing curve with no flag, EASE_IN, EASE_OUT and both (scenes/easing), against BYOND's curves filmed with
    odh.py film (golden: progress at each tenth of the move). OD clients kept the default tick rate, so animations
    ran 1.5 times too long at world.fps 20; BACK and JUMP had the wrong shape, and no flag meant EASE_OUT for all."""
    measure = scene_module("easing", "measure")
    golden_file = HERE / "golden" / f"client_{case}.json"
    if golden:
        odh("scene", case, 700, 700, "--wait", 3)
        film = HERE.parent / "out" / f"scene_{case}_by"
        import shutil
        shutil.rmtree(film, ignore_errors=True)
        odh("film", "by", 4500, case, "--scene")
        by = measure.table(measure.measure(film))
        golden_file.write_text(json.dumps({f"{c} {r}": v for (c, r), v in by.items()}, indent=1, sort_keys=True), "utf-8")
        odh("stop", "scene")
    want = {tuple(map(int, k.split())): {int(t): v for t, v in tab.items()} for k, tab in
            json.loads(golden_file.read_text("utf-8")).items()}

    # Filmed like BYOND (not the probe), so both have the same delay from the animation to the screen
    odh("scene", case, 700, 700, "--od-only", "--wait", 0)
    film = HERE.parent / "out" / f"scene_{case}_od"
    import shutil
    shutil.rmtree(film, ignore_errors=True)
    odh("film", "od", 4500, case, "--scene")
    got = measure.table(measure.measure(film))

    fails = []
    for key, tab in sorted(want.items()):
        name = f"{measure.CURVES[key[0]]} {measure.FLAGS[key[1]]}"
        for k in range(1, 10):
            if k not in tab or k not in got.get(key, {}):
                continue
            # Skip a tenth where the curve jumps: the average of the samples there depends on their timing
            if any(abs(tab[k] - tab.get(n, tab[k])) > 0.3 for n in (k - 1, k + 1)):
                continue
            if abs(got[key][k] - tab[k]) > 0.08:
                fails.append(f"{case}: {name}: at {k / 10:.1f} of the time {got[key][k]:.2f} of the way, BYOND {tab[k]:.2f}")
                break
    return fails


def run_animations(case, golden):
    """TGMC's animations (scenes/animations: the animation library, SpinAnimation, do_jitter_animation, Shake), each
    on an arrow named after its proc. Probe screens for 8.5 s (two cycles of the scene). Every animation must pass through at
    least 4 different looks (OD froze SpinAnimation: its loop is an unnamed argument, and OD dropped those), and
    some must do what they are for: spins turn all the way, tosses go up and come back, flashes change colour,
    the quick teleport out ends invisible."""
    import math
    p = Probe("odprobe")
    odh("scene", case, 700, 700, "--od-only", "--wait", 2, "--cvar", p.cvar)
    samples = {}
    try:
        p.wait_ready()
        # Two 4 s cycles of the scene: a quick teleport is invisible for most of one, and a jitter can roll no move
        t_end = time.time() + 8.5
        while time.time() < t_end:
            for x in p.screen()["sprites"]:
                if x.get("icon_state") == "arrow" and x.get("name"):
                    samples.setdefault(x["name"], []).append(x)
            time.sleep(0.02)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]

    def look(s):
        t = s.get("transform") or [1, 0, 0, 0, 1, 0]
        return (tuple(round(v, 2) for v in t), tuple(round(v, 2) for v in s.get("color") or []),
                round(s.get("alpha", 1), 2), round(s["x"]), round(s["y"]))

    def angle(s):
        a, b = s["transform"][0], s["transform"][1]
        return math.degrees(math.atan2(b, a)) % 360

    fails = []
    expected = ["SpinAnimation", "animation_spin", "do_jitter_animation", "Shake", "animation_wrist_flick",
                "animation_toss_snatch", "animation_toss_flick", "animation_flash_color", "animation_horror_flick",
                "animatation_displace_reset", "animation_teleport_quick_out", "animation_teleport_quick_in",
                "animation_teleport_magic_out", "animation_teleport_magic_in", "animation_teleport_spooky_out",
                "animation_teleport_spooky_in", "animation_destruction_fade", "animation_destruction_knock_fade"]
    for name in expected:
        got = samples.get(name, [])
        looks = {look(s) for s in got}
        # The jitter and the displace move 1 or 2 px for a few ticks: few looks, but more than one
        if len(looks) < (2 if name in ("do_jitter_animation", "animatation_displace_reset") else 4):
            fails.append(f"{case}: {name}: only {len(looks)} different looks in {len(got)} frames (frozen?)")
    for name in ("SpinAnimation", "animation_spin"):
        sectors = {int(angle(s) // 60) for s in samples.get(name, []) if any(s["transform"][:2])}
        if len(sectors) < 4:
            fails.append(f"{case}: {name}: turned through {len(sectors)} of 6 sectors; a spin goes all the way round")
    # BYOND keeps the size while it turns (scenes/animations/measure.py on both films); OD mixed the matrix numbers,
    # and a turning sprite shrank to half its size at 90 degrees
    for name in ("SpinAnimation", "animation_spin", "animation_wrist_flick"):
        scales = [math.hypot(s["transform"][0], s["transform"][3]) for s in samples.get(name, [])]
        if scales and min(scales) < 0.95:
            fails.append(f"{case}: {name}: scale went down to {min(scales):.2f} while it turned, BYOND keeps 1")
    for name in ("animation_toss_snatch", "animation_toss_flick"):
        ys = [s["y"] for s in samples.get(name, [])]
        if not ys or max(ys) - min(ys) < 8:
            fails.append(f"{case}: {name}: rose {max(ys) - min(ys) if ys else 0} px, BYOND 18")
    for name in ("animation_flash_color", "animation_horror_flick", "animation_teleport_spooky_out"):
        colors = {tuple(round(v, 2) for v in s.get("color") or []) for s in samples.get(name, [])}
        if len(colors) < 2:
            fails.append(f"{case}: {name}: colour never changed")
    # Spooky in goes from white to #551a8b (0.33, 0.10, 0.55) and back. OD mixed the colours and then turned the
    # mix from sRGB to linear: the purple came out near black
    spooky = [s.get("color") for s in samples.get("animation_teleport_spooky_in", []) if s.get("color")]
    if spooky and min(c[2] for c in spooky) < 0.45:
        fails.append(f"{case}: animation_teleport_spooky_in: blue went down to {min(c[2] for c in spooky):.2f}, "
                     f"#551a8b is 0.55")
    alphas = [s.get("alpha", 1) for s in samples.get("animation_teleport_quick_out", [])]
    if alphas and min(alphas) > 0.3:
        fails.append(f"{case}: animation_teleport_quick_out: alpha never under {min(alphas):.2f}, BYOND fades to 0")
    return fails


SKINBOOLS = {  # BYOND's values, from the parity skin suite golden
    "text-wrap=on": "true", "text-wrap=TRUE": "false", "text-wrap=2": "true", "text-wrap=-1": "true",
    "text-wrap=yes": "false", "text-wrap=1": "true", "text-wrap=true": "true",
    "mainwindow.is-visible": "true", "mainwindow.is-maximized": "false", "mainwindow.is-fullscreen": "false",
    "win2": "is-visible=true;is-minimized=false;is-maximized=false",
    "m_item.is-disabled": "false", "m_item.is-disabled=true": "true", "f5": "pass-through=false;is-disabled=false"}


def run_skinbools(case, golden):
    """Boolean skin properties through winget() (scenes/skinbools). OD read "on", "2" and "-1" as false and "TRUE"
    as true, said every shown window was maximized, and had no is-fullscreen, macro is-disabled and
    pass-through, or menu is-disabled (winget gave ""). The probe's winget gave 1/0 where DM gets true/false."""
    p = Probe("odprobe")
    odh("scene", case, 400, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    res = HERE.parent / "scenes" / case / "results_od.txt"
    res.unlink(missing_ok=True)
    fails = []
    try:
        p.wait_ready()
        if (v := p.winget("win2", "is-visible")) != "false":
            fails.append(f"{case}: probe winget win2 is-visible gave {v!r}, DM gets 'false'")
        p.command("check")
        for _ in range(100):
            if res.exists() and res.read_text("utf-8").count("\n") >= len(SKINBOOLS):
                break
            time.sleep(0.1)
        else:
            return fails + [f"{case}: no results from the check verb"]
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]
    got = dict(l.split("\t", 1) for l in res.read_text("utf-8").splitlines() if "\t" in l)
    return fails + [f"{case}: {k} gave {got.get(k)!r}, BYOND {v!r}" for k, v in SKINBOOLS.items() if got.get(k) != v]


def run_mappreview(case, golden):
    """Screen objects on a map control a tgui page makes (scenes/mappreview, TGMC's preferences character preview).
    The control centres its content: it moved the KEEP_TOGETHER mob but not the overlays in its group, so they
    drew far from the body, outside the group's texture. TGMC's preview showed nothing (black)."""
    p = Probe("odprobe")
    odh("scene", case, 800, 600, "--od-only", "--wait", 0, "--cvar", p.cvar)
    got = None
    try:
        p.wait_ready()
        for _ in range(50):
            got = p.mapscreen("prefmap")
            if len(got.get("sprites", [])) >= 4:
                break
            time.sleep(0.1)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    if len(got.get("sprites", [])) < 4:
        return [f"{case}: {len(got.get('sprites', []))} sprites on prefmap, want the 4 previews"]
    members = [g.split("\t") for g in got.get("groups") or []]
    dots = [m for m in members if m[1] == "dot"]
    bad = [m for m in dots if (float(m[2]), float(m[3])) != (8, 0)]
    if len(dots) != 4 or bad:
        return [f"{case}: the overlay should sit 8,0 from the mob in each of 4 groups; got {members}"]
    # The control zooms to fit its screen objects (zoom 0): 4 tiles across 400 px, 100 px a tile. BYOND's capture
    # of TGMC's preview (tour 26_tgui_preferences popup_0) shows the same: 4 figures 100 px apart in a 400x100
    # control. OD drew them at a fixed 2x, 32 px apart, so they overlapped.
    from PIL import Image
    odh("shot", case, "od", "--scene")
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    px = im.load()
    cols = sorted({x for x in range(im.width) for y in range(im.height) if px[x, y] == (255, 0, 0)})
    runs = []
    for x in cols:
        if runs and x - runs[-1][1] <= 2:
            runs[-1][1] = x
        else:
            runs.append([x, x])
    centres = [(a + b) / 2 for a, b in runs]
    gaps = [round(b - a) for a, b in zip(centres, centres[1:])]
    widths = [b - a + 1 for a, b in runs]
    if len(runs) != 4 or any(abs(g - 100) > 3 for g in gaps) or any(abs(w - 41) > 4 for w in widths):
        return [f"{case}: want 4 arrow heads 100 px apart, about 41 px wide (zoom 3.125); got centres {centres}, "
                f"widths {widths}"]
    # Each preview has the 40,40,40 floor tile under it. The control must show those bytes, as the main map does
    # (BYOND shows TGMC's larva preview in the icon's own colours). OD sRGB-encoded the control's image a second
    # time: the tile came out lighter and the larva pink instead of dark red.
    # The control: 400x100 around the arrows (the main map's own floor is the same grey, so only look there)
    red_rows = [y for y in range(im.height) if px[round(centres[0]), y] == (255, 0, 0)]
    x0, y0 = round(centres[0]) - 45, red_rows[0] - 8
    area = [(x, y) for x in range(x0, x0 + 390) for y in range(y0, y0 + 80)]
    tile = (40, 40, 40)
    near = sum(1 for x, y in area if all(abs(a - b) <= 2 for a, b in zip(px[x, y], tile)))
    if near < len(area) // 2:
        from collections import Counter
        common = Counter(px[x, y] for x, y in area).most_common(3)
        return [f"{case}: want the 40,40,40 floor under the previews (at least {len(area) // 2} px), got {near}; "
                f"most common colours there {common}"]
    # T62: browse(null) closes the window and the map control in it; the next page in the same window has none.
    # OD kept the control: TGMC's camera tablet map drew a black box over the next TGUI window.
    try:
        live_before = p.send("viewports").get("live")
        p.command("reopen")
        left = None
        for _ in range(30):
            left = p.winget("prefmap", "type")
            if not left:
                break
            time.sleep(0.1)
        if left:
            return [f"{case}: after browse(null) and a new page in prefwin, the map control prefmap is still there "
                    f"({left!r})"]
        # LOG-5: the removed control kept its viewport (render target) until the GC found it: "Viewport N got leaked"
        live = p.send("viewports").get("live")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    if live != live_before - 1:
        return [f"{case}: map viewports {live_before} before the close, {live} after; want {live_before - 1}"]
    return []


def run_podmenu(case, golden):
    """TG-42 (/tg/: the supply pod launcher drops the FPS). scenes/podmenu: a tgui-like page with a map control that
    shows the pod bay (vis_contents holder, fill, a copy of the plane masters). A second map control shows only its
    screen objects, but OD also drew the whole world view in its viewport each frame (2 world view draws a frame), and
    drew its own planes each frame also when nothing changed (no frame hold for it). Counts over 1 s with the page
    closed, open, closed: world view draws a window frame (want 1), render targets made (want 2 or less), main frames
    drawn in full in the still scene (want 2 or less), open: map control frames drawn in full (want 2 or less) and
    shown (want one a frame); a pick on the main map finds the mob; the main map's pixels do not change."""
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    errors = []

    def window(label):
        a = p.send("status")
        deadline = time.time() + 2
        while time.time() < deadline and p.send("status")["frames_held"] == a["frames_held"]:
            time.sleep(0.05)  # the first held frame: the views are settled
        a, t0 = p.send("status"), time.time()
        while time.time() - t0 < 1:  # a fixed span: the counts in it are the measure
            time.sleep(0.1)
        b = p.send("status")
        frames = max(b["clyde_frames"] - a["clyde_frames"], 1)
        views = (b["frames_rendered"] + b["frames_held"]) - (a["frames_rendered"] + a["frames_held"])
        made, drawn = b["rt_made"] - a["rt_made"], b["frames_rendered"] - a["frames_rendered"]
        print(f"  {case}: {label}: {frames} frames, {views} world view draws, {drawn} drawn in full, {made} render "
              f"targets made")
        if views > frames * 1.1 + 1:
            errors.append(f"{case}: {label}: {views} world view draws in {frames} frames, want 1 a frame")
        if made > 2:
            errors.append(f"{case}: {label}: {made} render targets made in 1 s, want 2 or less")
        if drawn > 2:
            errors.append(f"{case}: {label}: {drawn} of {frames} main frames drawn in full in the still scene, want "
                          f"2 or less")
        if label != "open":
            return
        map_drawn = b.get("map_frames_rendered", 0) - a.get("map_frames_rendered", 0)
        map_shown = map_drawn + b.get("map_frames_held", 0) - a.get("map_frames_held", 0)
        print(f"  {case}: {label}: map control: {map_drawn} drawn in full, {map_shown} shown")
        if map_drawn > 2 or map_shown < frames * 0.9:
            errors.append(f"{case}: {label}: the still map control: {map_drawn} of {map_shown} frames drawn in full "
                          f"in {frames} window frames, want 2 or less and one shown a frame")

    def picture():
        d = p.dir / "framedump"
        for f in d.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        return next(d.glob("*.png")).read_bytes()

    def same_map(a, b):
        # The page's popup sits at the window's right edge (x 560 on): the map is left of it
        from PIL import Image
        import io
        ia, ib = (Image.open(io.BytesIO(x)).convert("RGB") for x in (a, b))
        box = (0, 0, 540, 400)
        return ia.crop(box).tobytes() == ib.crop(box).tobytes()

    try:
        s = p.wait_ready()
        mob = p.find(s, name="player")
        if not mob:
            return [f"{case}: the mob is not in the probe screen dump"]
        mob = mob[0]
        p.set_cvar("opendream.perf_display", 0)  # a saved full display changes its text 4 times a second
        window("closed")
        before = picture()
        p.command("podopen")
        got = {}
        for _ in range(50):
            got = p.mapscreen("podmap")
            if len(got.get("sprites", [])) >= 3:
                break
            time.sleep(0.1)
        if len(got.get("sprites", [])) < 3:
            return [f"{case}: {len(got.get('sprites', []))} sprites on podmap, want the fill, camera and relay"]
        window("open")
        picked = p.pick(mob["x"] + mob["w"] / 2, mob["y"] + mob["h"] / 2)
        hit = picked.get("name") or picked.get("why")
        if hit != "player":
            errors.append(f"{case}: open: a pick on the mob gave {hit!r}, want player")
        n = len(p.screen()["sprites"])
        if n != len(s["sprites"]):
            errors.append(f"{case}: open: the probe screen dump has {n} sprites, {len(s['sprites'])} closed")
        after = picture()
        if not same_map(before, after):
            (OUT / f"{case}_closed.png").write_bytes(before)
            (OUT / f"{case}_open.png").write_bytes(after)
            errors.append(f"{case}: open: the main map's pixels changed (out/{case}_closed.png, {case}_open.png)")
        # A change in the bay shows in the control (its popup is at the window's right edge, x 560 on)
        def blue(png):
            from PIL import Image
            import io
            im = Image.open(io.BytesIO(png)).convert("RGB").crop((560, 0, 640, 400))
            return sum(1 for r, g, b in im.getdata() if b > 150 and r < 100 and g < 100)

        blue_before = blue(after)
        p.command("podchange")
        blue_after = blue_before
        deadline = time.time() + 3
        while time.time() < deadline and blue_after > blue_before // 10:
            blue_after = blue(picture())
        print(f"  {case}: bay blue pixels in the control {blue_before} -> {blue_after} after podchange")
        if blue_before < 500 or blue_after > blue_before // 10:
            errors.append(f"{case}: the bay in the control: {blue_before} blue pixels open, {blue_after} after the "
                          f"turfs went black; want 500 or more, then a tenth or less")
        # No frame cap: the held maps are drawn in full once a second, hundreds of frames apart. The render target
        # pool freed targets idle for 600 frames, so each full draw made its targets again (/tg/: 46-51 a second).
        p.set_cvar("display.vsync", "false")
        p.command("podfast")
        a, t0 = p.send("status"), time.time()
        while time.time() - t0 < 2.5:  # a fixed span: two full draws of each held map at least
            time.sleep(0.1)
        b = p.send("status")
        fast, made = b["clyde_frames"] - a["clyde_frames"], b["rt_made"] - a["rt_made"]
        print(f"  {case}: no cap: {fast} frames in 2.5 s, {made} render targets made")
        if fast < 1500 or made > 2:
            errors.append(f"{case}: no cap: {made} render targets made in {fast} frames (2.5 s), want 2 or less in "
                          f"1500 or more")
        p.set_cvar("display.vsync", "true")
        p.command("podclose")
        window("closed again")
    except ProbeError as e:
        return errors + [f"{case}: probe: {e}"]
    return errors


def run_planescale(case, golden):
    """A plane master's transform scales its render target image, so the relay shows the plane scaled about the view
    centre (scenes/planescale; TGMC scales lower z-levels 0.965 a level). The BYOND tour captures of multiz_debug show
    the lower level shrunk toward the centre. OD drew the image unscaled: red sat on green, full size."""
    odh("scene", case, 400, 400, "--od-only", "--wait", 2, "--shot")
    found = boxes(OUT / f"scene_{case}_od.png", {"red": "#FF0000", "green": "#00FF00", "blue": "#0000FF"})
    if len(found) != 3:
        return [f"{case}: want red, green and blue on screen; got {found}"]

    def centre(b):
        return (b[0] + b[2]) / 2, (b[1] + b[3]) / 2

    (gx, gy), (bx, by), (rx, ry) = centre(found["green"]), centre(found["blue"]), centre(found["red"])
    gw, rw = found["green"][2] - found["green"][0] + 1, found["red"][2] - found["red"][0] + 1
    want = ((gx + bx) / 2, (gy + by) / 2)
    if abs(rw - gw / 2) > 2 or abs(rx - want[0]) > 2 or abs(ry - want[1]) > 2:
        return [f"{case}: red should be half of green ({gw} px) half way to blue, at {want}; got {rw} px at "
                f"{(rx, ry)}"]
    return []


def run_planemargin(case, golden):
    """A plane's render target image is the view plus one tile on each side (BYOND, measured: a bare relay lines up
    at 1:-32,1:-32), so a plane master scaled down shows that margin at the view edge (scenes/planemargin; TGMC lower
    z-levels, tour multiz_level2/3 had black strips at the screen border). Red fills a 9x9 map on a plane scaled 0.5
    in a 7x7 view: 4.5 tiles wide, not 3.5."""
    odh("scene", case, 400, 400, "--od-only", "--wait", 2, "--shot")
    found = boxes(OUT / f"scene_{case}_od.png", {"red": "#FF0000", "blue": "#0000FF"})
    if len(found) != 2:
        return [f"{case}: want red and blue on screen; got {found}"]
    tile = found["blue"][2] - found["blue"][0] + 1
    red = found["red"][2] - found["red"][0] + 1, found["red"][3] - found["red"][1] + 1
    if any(abs(r / tile - 4.5) > 0.1 for r in red):
        return [f"{case}: the scaled plane should be 4.5 tiles ({tile} px a tile) wide and high; got {red} px"]
    return []


def run_premultmask(case, golden):
    """An alpha mask filter on a plane master scales the plane's colour with its alpha: the image is premultiplied
    (scenes/premultmask; TGMC's lighting plate masked by emissives). It scaled only the alpha, so a white multiply
    plane at half alpha made the floor 1.5x brighter. BYOND: BLEND_MULTIPLY by white leaves the floor as it is, and
    the tour's BYOND captures show lit vendors at their icon colours. The masked tile must match the rest."""
    from PIL import Image
    odh("scene", case, 400, 400, "--od-only", "--wait", 2, "--shot")
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    # View 7x7 tiles in the 361x361 map at 19,31: tile 2,2 is the second column, second row from the bottom
    tile = 361 / 7
    masked = im.getpixel((round(19 + 1.5 * tile), round(31 + 361 - 1.5 * tile)))
    plain = im.getpixel((round(19 + 4.5 * tile), round(31 + 361 - 4.5 * tile)))
    if plain != (128, 128, 128) or max(abs(a - b) for a, b in zip(masked, plain)) > 3:
        return [f"{case}: the floor should be (128, 128, 128) everywhere; masked tile {masked}, elsewhere {plain}"]
    return []


def run_rtstencil(case, golden):
    """Render target passes skip the stencil clear of a pass exit while the target's stencil is still all set
    (engine cvar display.rt_pass_skip bit 2). Probe stenciltest: in a target a pass with no stencil, a draw that
    writes 1 to the left half's stencil, a second pass, then a red draw where the stencil is 0xFF: all red, as each
    exit cleared it. Run with the skip on, off, and on with the test break (the stencil test turned on marks
    nothing): the break must leave the left half green, else the probe cannot see a stale stencil.
    RTPASS_BREAK=1: the break also in the first run (failing first). Also the scene's own passes: clears and
    uniform buffer uploads skipped. Scene premultmask (plane master, alpha mask)."""
    p = Probe("odprobe")
    odh("scene", "premultmask", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    first_break = os.environ.get("RTPASS_BREAK") == "1"
    runs = [("skip on", 3, first_break, True), ("skip off", 0, False, True), ("break", 3, True, False)]
    try:
        p.wait_ready()
        a = p.send("rtpass")
        time.sleep(0.3)  # frames of the scene's own passes; no event to wait on
        b = p.send("rtpass")
        if b["rt_passes"] - a["rt_passes"] < 2:
            fails.append(f"{case}: no render target passes counted ({a} -> {b})")
        elif b["stencil_skipped"] == 0 or b["ubo_skipped"] == 0:
            fails.append(f"{case}: no stencil clear or uniform upload skipped ({b})")
        for name, skip, brk, want_all in runs:
            p.set_cvar("display.rt_pass_skip", str(skip))
            p.set_cvar("display.rt_pass_skip_break", "true" if brk else "false")
            start = p.send("stenciltest")["runs"]
            p.send("stenciltest", "run")
            deadline, got = time.time() + 5, None
            while time.time() < deadline:
                got = p.send("stenciltest")
                if got["runs"] > start and got["left_red"] >= 0:
                    break
                time.sleep(0.05)
            if not got or got["left_red"] < 0:
                fails.append(f"{case} {name}: no probe result ({got})")
                continue
            half = 16 * 32
            all_red = got["left_red"] == half and got["right_red"] == half
            if want_all and not all_red:
                fails.append(f"{case} {name}: stale stencil, red px left {got['left_red']} right {got['right_red']} of {half}")
            if not want_all and (got["left_red"] != 0 or got["right_red"] != half):
                fails.append(f"{case} {name}: the break should leave the left half green: {got}")
    finally:
        try:
            p.set_cvar("display.rt_pass_skip", "3")
            p.set_cvar("display.rt_pass_skip_break", "false")
        except Exception:
            pass
    return fails


def run_tgparallax(case, golden):
    """TG-4 (/tg/: space black for a living mob, 15 % as a ghost): scenes/tgparallax, tg's plane chain with its
    filters set as add_filter() does (filters = filter_cache). Space on the left of the map, floor on the right; the
    verb "ghost" sets the lighting cutoff from 0 (living) to 15 (ghost). OD deleted the filter objects of filter_cache, so the
    lighting plate lost its emissive mask: space was 0,0,0 (living) and 1.4,1.4,2.4 (ghost). BYOND (recorded, mean RGB):
    space 8.6,10.6,15.5 in both; floor 0,0,0 living, 12,13,14 ghost."""
    from PIL import Image
    p = Probe("odprobe")
    odh("scene", case, 500, 520, "--od-only", "--wait", 0, "--cvar", p.cvar)
    dump_dir = p.dir / "framedump"

    def means():
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        frames = sorted(dump_dir.glob("*.png"))
        if not frames:
            return None
        im = Image.open(frames[-1]).convert("RGB")
        w, h = im.size
        out = []
        for x0, x1 in ((0.06, 0.46), (0.62, 0.94)):
            box = im.crop((round(w * x0), round(h * 0.1), round(w * x1), round(h * 0.9)))
            px = list(box.get_flattened_data() if hasattr(box, "get_flattened_data") else box.getdata())
            out.append(tuple(round(sum(c[i] for c in px) / len(px), 1) for i in range(3)))
        return out

    def near(a, b, tol=1.5):
        return max(abs(x - y) for x, y in zip(a, b)) <= tol

    space_want, living_want, ghost_want = (8.6, 10.6, 15.5), (0, 0, 0), (12, 13, 14)
    living = ghost = last = None
    try:
        p.wait_ready()
        for want in (living_want, ghost_want):
            if want is ghost_want:
                p.command("ghost")
            deadline, got = time.time() + 3, None
            while time.time() < deadline and got is None:
                last = means()
                if last and near(last[0], space_want) and near(last[1], want):
                    got = last
            if want is living_want:
                living = got
            else:
                ghost = got
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: living {living}, ghost {ghost}, last {last}")
    fails = []
    if living is None:
        fails.append(f"{case}: living: space and floor never {space_want} and {living_want} (BYOND); last {last}")
    if ghost is None:
        fails.append(f"{case}: ghost: space and floor never {space_want} and {ghost_want} (BYOND); last {last}")
    return fails


def run_tgnightvis(case, golden):
    """TG-28 / TG-38 (Bubberstation: bloodsucker eyes "amplify colours", worst under emergency lights):
    scenes/tgnightvis, tg's turf lighting objects (corner colours in a colour matrix) under the lighting plate's
    light_cutdown / light_cutup colour filters, set as add_filter() does. Five column groups: dark, white 0.6,
    emergency red, dim red, mixed corners (not checked: scaled). Verbs: "eyes" (colour cutoffs 25,8,5), "emerg"
    (lighting objects change at run time: dark -> dim red, white -> red, dim red -> dark), "normal", "plain".
    BYOND 516 (recorded by -D EYES / EMERG / both, mean RGB of the groups' middle columns): a cutoff is a floor under
    each channel, max(light, cutoff) x floor. Without TG-4's fix (the release of the report) the plate kept only
    light_cutup: every pixel got +cutoff, white 120 -> 170 red, emergency red 150 -> 200."""
    from PIL import Image
    p = Probe("odprobe")
    odh("scene", case, 520, 540, "--od-only", "--wait", 0, "--cvar", p.cvar)
    dump_dir = p.dir / "framedump"

    def means():
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        frames = sorted(dump_dir.glob("*.png"))
        if not frames:
            return None
        im = Image.open(frames[-1]).convert("RGB")
        w, h = im.size
        out = []
        for g in range(4):
            box = im.crop((round(w * (3 * g + 1.2) / 15), round(h * 0.2), round(w * (3 * g + 1.8) / 15), round(h * 0.8)))
            px = list(box.get_flattened_data() if hasattr(box, "get_flattened_data") else box.getdata())
            out.append(tuple(round(sum(c[i] for c in px) / len(px), 1) for i in range(3)))
        return out

    def near(a, b, tol=2):
        return all(max(abs(x - y) for x, y in zip(ga, gb)) <= tol for ga, gb in zip(a, b))

    steps = [
        ("plain", None, [(0, 0, 0), (120, 120, 120), (150, 30, 30), (60, 12, 12)]),
        ("eyes", "eyes", [(50, 16, 10), (120, 120, 120), (150, 30, 30), (60, 16, 12)]),
        ("emerg+eyes", "emerg", [(60, 16, 12), (150, 30, 30), (150, 30, 30), (50, 16, 10)]),
        ("emerg", "plain", [(60, 12, 12), (150, 30, 30), (150, 30, 30), (0, 0, 0)]),
        ("normal", "normal", [(0, 0, 0), (120, 120, 120), (150, 30, 30), (60, 12, 12)]),
    ]
    fails, last = [], None
    try:
        p.wait_ready()
        for name, verb, want in steps:
            if verb:
                p.command(verb)
            deadline, got = time.time() + 3, None
            while time.time() < deadline and got is None:
                last = means()
                if last and near(last, want):
                    got = last
            print(f"  {case}: {name}: {got or last}")
            if got is None:
                fails.append(f"{case}: {name}: groups {last}, BYOND {want}")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return fails


def run_goonlight(case, golden):
    """Goonstation's lighting (scenes/goonlight): plane 5 is a BLEND_MULTIPLY plane master of BLEND_ADD corner tiles
    (RGBA = weights of four corners, through a colour matrix), plus ambient light that a KEEP_TOGETHER BLEND_ADD
    screen object adds from its vis_contents item, which has PLANE_MASTER in its flags. OD took that item as the
    plane master of plane 5: the light was drawn over the world, and the floor was hidden (a grey screen in the
    scene; white blobs and black walls in the game). BYOND (recorded): every pixel is the floor colour times
    (0.5, 0.75, 0.5)."""
    from PIL import Image
    odh("scene", case, 400, 400, "--od-only", "--wait", 2, "--shot")
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    # View 7x7 tiles in the 361x361 map at 19,31
    tile = 361 / 7
    bad = []
    for tx in range(7):
        for ty in range(7):
            want = (32, 96, 96) if (tx + ty) % 2 else (96, 96, 32)
            for fx, fy in ((0.5, 0.5), (0.15, 0.2), (0.85, 0.8)):
                got = im.getpixel((round(19 + (tx + fx) * tile), round(31 + 361 - (ty + fy) * tile)))
                if max(abs(a - b) for a, b in zip(got, want)) > 3:
                    bad.append(f"{tx + 1},{ty + 1}@{fx},{fy} {got} (want {want})")
    if bad:
        return [f"{case}: {len(bad)} of 147 points not floor x (0.5, 0.75, 0.5): {bad[:4]}"]
    return []


def run_zoomnormal(case, golden):
    """T33 (TGMC: thin warning stripes flicker while walking): zoom-mode "normal", the default of a map control, at a
    zoom that is not a whole number. scenes/zoomnormal: white vertical lines, 1 px wide, on black; a 224 px map in a
    window of 400 (zoom about 1.61). Each line must have the same weight on the screen (the sum of its pixels across
    one row, in whole pixels: the zoom). With nearest sampling a line was 1 or 2 pixels wide by its place.
    The eye glides east and west all the time; each of 40 frames is checked (T33 came back: during a glide the view
    is at a part of a pixel)."""
    from PIL import Image
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        # The eye glides 0.55 s and stands 0.55 s: 120 frames (over 1.1 s at 100 fps) hold a glide
        dump = p.framedump(120, 40)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted((p.dir / "framedump").glob("*.png"))
    bad = []
    for f in frames:
        im = Image.open(f).convert("RGB")
        w, h = im.size
        runs, cur = [], None
        for x in range(w):
            v = im.getpixel((x, h // 2))[0]
            if v > 8:
                cur = (cur or 0) + v
            elif cur:
                runs.append(cur / 255)
                cur = None
        if len(runs) < 20:
            bad.append(f"{f.name}: {len(runs)} lines in the middle row, want 20 or more")
            continue
        mid = sorted(runs)[len(runs) // 2]
        if not 1.3 < mid < 1.9 or max(runs) - min(runs) > 0.15:
            bad.append(f"{f.name}: line weights {min(runs):.2f} to {max(runs):.2f} px (middle {mid:.2f})")
    if len(frames) < 10:
        return [f"{case}: {len(frames)} frames kept, want 10 or more ({dump})"]
    if bad:
        return [f"{case}: {len(bad)} of {len(frames)} frames have lines not all the same, about 1.61 px: {bad[:4]}"]
    return []


def run_popupplanes(case, golden):
    """T62 (TGMC: a camera tablet makes the whole screen black, its view wrong). scenes/popupplanes (BYOND recorded,
    by.png): a second map control of the skin with its own plane master and relay, with the same render_target
    "*game" as the main map's (TGMC's plane_master_group/popup). OD drew nothing on a skin map control (its viewport
    was 0x0: made before the icon size came), and with one table of render targets for all maps the main map drew
    its planes into map2's small target: the main map went black. A screen object at map2:2,2 has the turfs 1,1 to
    2,2 in its vis_contents (TGMC's camera view): BYOND keeps their places to each other (blue turf 2,2 at map2 tile
    3,3); OD drew all at 2,2."""
    from PIL import Image
    want = {"main": ((100, 100), (48, 160, 48)), "map2 1,1": ((501, 218), (192, 48, 48)),
            "map2 2,2": ((576, 143), (48, 160, 48)), "map2 3,3": ((650, 68), (48, 48, 192))}
    odh("scene", case, 700, 500, "--od-only", "--wait", 0)
    png = OUT / f"scene_{case}_od.png"
    bad = []
    end = time.time() + 10
    while time.time() < end:
        odh("shot", case, "od", "--scene")
        im = Image.open(png).convert("RGB")
        bad = [f"{n} {im.getpixel(xy)} (want {c})" for n, (xy, c) in want.items()
               if max(abs(a - b) for a, b in zip(im.getpixel(xy), c)) > 4]
        if not bad:
            return []
    return [f"{case}: {'; '.join(bad)}"]


def run_ktvis(case, golden):
    """A vis_contents item is part of its KEEP_TOGETHER holder's group (scenes/ktvis; BYOND recorded): the group gets
    the holder's colour (red), alpha (half white) and blend (BLEND_ADD: floor + #404040), also when the item has
    RESET_COLOR and RESET_ALPHA. OD drew the items apart: white, white, and grey over the floor. Goonstation adds its
    ambient light so."""
    from PIL import Image
    odh("scene", case, 400, 400, "--od-only", "--wait", 2, "--shot")
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    tile = 361 / 7
    fails = []
    for name, (tx, ty), want in (("red", (1, 1), (255, 0, 0)), ("half", (4, 4), (160, 192, 224)),
                                 ("add", (1, 4), (128, 192, 255))):
        got = im.getpixel((round(19 + (tx + 0.5) * tile), round(31 + 361 - (ty + 0.5) * tile)))
        if max(abs(a - b) for a, b in zip(got, want)) > 3:
            fails.append(f"{case}: {name} holder at {tx + 1},{ty + 1} is {got}, want {want}")
    # The added group is one tile, as the others. The group image is copied with colour bled into its clear edge
    # texels; BLEND_ADD added that colour too, so the square was 2 px larger on each side.
    found = boxes(OUT / f"scene_{case}_od.png", {"red": "#FF0000", "add": "#80C0FF"})
    if len(found) == 2:
        sizes = {n: (b[2] - b[0] + 1, b[3] - b[1] + 1) for n, b in found.items()}
        if any(abs(a - b) > 1 for a, b in zip(sizes["add"], sizes["red"])):
            fails.append(f"{case}: the added square is {sizes['add']} px, the red one {sizes['red']} px")
    return fails


def run_visinherit(case, golden):
    """TG-25 (scenes/visinherit). /tg/ pipes draw their gas through one shared vis_contents item with
    VIS_INHERIT_ICON_STATE, whose color is animate()d: OD drew an item that had been animated as itself (state "",
    the red error picture, times its colour: black pipes). 2,2 must be green, 2,4 (VIS_INHERIT_ICON, alpha animated)
    blue. Before: black and red."""
    return vis_tiles(case, {"gas 2,2": ((1, 1), (0, 255, 0)), "icon 2,4": ((1, 3), (0, 0, 255))})


def run_visshared(case, golden):
    """TG-12 (scenes/visinherit). 4,2 and 6,2 share one vis_contents item; 6,2 drops it before the client joins. OD
    kept one PVS override per item, not a count: the drop stopped sending it to everyone, so 4,2 (alpha 0 holder,
    RESET_ALPHA item: /tg/ plastic flaps) was empty. It must be white, 6,2 the grey floor."""
    return vis_tiles(case, {"shared 4,2": ((3, 1), (255, 255, 255)), "dropped 6,2": ((5, 1), (128, 128, 128))})


def vis_tiles(case, want):
    """scenes/visinherit: each named tile's middle has its colour, and still has it after the animations end"""
    from PIL import Image
    odh("scene", "visinherit", 400, 400, "--od-only", "--wait", 0)
    png = OUT / "scene_visinherit_od.png"
    tile = 361 / 7
    bad = []
    start = time.time()
    while time.time() < start + 8:
        odh("shot", "visinherit", "od", "--scene")
        im = Image.open(png).convert("RGB")
        got = {n: im.getpixel((round(19 + (tx + 0.5) * tile), round(31 + 361 - (ty + 0.5) * tile)))
               for n, ((tx, ty), _) in want.items()}
        bad = [f"{n} is {got[n]}, want {c}" for n, (_, c) in want.items()
               if max(abs(a - b) for a, b in zip(got[n], c)) > 4]
        if not bad and time.time() > start + 1.5:  # the animations end 0.7 s after login: still right after them
            return []
    return [f"{case}: {'; '.join(bad)}"]


def marked_tiles(case, png, want, shots=8):
    """Each named tile (dx, dy from the green #00FF00 tile, y down) has its colour: shot again until so or timeout"""
    from PIL import Image
    bad = []
    end = time.time() + shots
    while True:
        odh("shot", case, "od", "--scene")
        im = Image.open(png).convert("RGB")
        me = boxes(png, {"me": "#00FF00"}).get("me")
        if me:
            size = me[2] - me[0] + 1
            cx, cy = (me[0] + me[2]) // 2, (me[1] + me[3]) // 2
            got = {n: im.getpixel((cx + dx * size, cy + dy * size)) for n, ((dx, dy), _) in want.items()}
            bad = [f"{n} is {got[n]}, want {c}" for n, (_, c) in want.items()
                   if max(abs(a - b) for a, b in zip(got[n], c)) > 4]
        else:
            bad = ["no green viewer tile"]
        if not bad or time.time() > end:
            return [f"{case}: {'; '.join(bad)}"] if bad else []


def run_thermals(case, golden):
    """TG-7 (/tg/ thermals show objs and mobs through walls). scenes/thermals (BYOND recorded, byond_*.png): behind
    an opaque wall a red obj (2 east, 1 north of the viewer) and a blue mob (2 east, 1 south). SEE_MOBS draws the
    mob only, SEE_OBJS the obj only, SEE_TURFS the floor only. OD drew every movable with SEE_MOBS or SEE_OBJS."""
    black, floor, red, blue = (0, 0, 0), (128, 128, 128), (255, 0, 0), (0, 0, 255)
    fails = []
    for defs, (obj, mob, turf) in ((("SM",), (black, blue, black)), (("SO",), (red, black, black)),
                                   (("SM", "ST"), (floor, blue, floor))):
        odh("scene", case, 400, 400, "--od-only", "--wait", 0, *sum((["-D", d] for d in defs), []))
        png = OUT / f"scene_{case}_{'_'.join(defs)}_od.png"
        fails += [f"{f} ({'+'.join(defs)})" for f in
                  marked_tiles(f"{case}_{'_'.join(defs)}", png, {"obj": ((2, -1), obj), "mob": ((2, 1), mob), "floor": ((2, 0), turf)})]
    return fails


def run_overrideimg(case, golden):
    """TG-8 (/tg/: dead in the body, no humans seen). scenes/overrideimg (BYOND recorded, byond.png): an override
    client image with no plane or layer (FLOAT_PLANE, FLOAT_LAYER) on a mob on plane -4 is drawn on the mob's plane
    and layer: over the red crate under it (layer 3), yellow. OD drew it on plane 0, under tg's render plates: red."""
    odh("scene", case, 400, 400, "--od-only", "--wait", 0)
    return marked_tiles(case, OUT / f"scene_{case}_od.png",
                        {"image": ((-2, 0), (255, 255, 0)), "no image": ((2, 0), (0, 0, 255))})


def run_eyesight(case, golden):
    """TG-36 (/tg/ chameleon projector: full bright view). scenes/eyesight (BYOND recorded, byond.png): the mob is in
    an obj (green) that is client.eye; BYOND uses the mob's see_invisible (25) and sight (SEE_MOBS). The obj with
    invisibility 20 (tg's lighting objects) is seen, the one with 30 not, the mob behind the wall is seen. OD used the
    eye's (an obj: 0, 0): floor, floor, black."""
    odh("scene", case, 400, 400, "--od-only", "--wait", 0)
    return marked_tiles(case, OUT / f"scene_{case}_od.png",
                        {"invisibility 20": ((-2, 0), (255, 255, 0)), "invisibility 30": ((-2, 2), (128, 128, 128)),
                         "mob behind wall": ((2, 1), (0, 0, 255))})


def run_invisimage(case, golden):
    """TG-29 (/tg/ xenobio camera marker missing). scenes/eyesight (BYOND recorded, byond.png): a client image (no
    override) on an obj with invisibility 60 over the client's see_invisible 25, as tg's marker image on its camera
    eye mob. BYOND draws the image (magenta at 2,6), not the obj. OD left out the whole atom: floor."""
    odh("scene", "eyesight", 400, 400, "--od-only", "--wait", 0)
    return marked_tiles("eyesight", OUT / "scene_eyesight_od.png", {"image": ((-2, -2), (255, 0, 255))})


def run_rtshadow(case, golden):
    """T34 (scenes/rtshadow; BYOND recorded): an overlay with a render_target (no "*") of a KEEP_TOGETHER atom is drawn
    as if it had no parent, on plane 0, not on the parent's plane. TGMC's light shadows are such overlays (black,
    they only feed the light's mask filter) on a BLEND_ADD light on the lighting plane: OD drew them on the lighting
    plane, so black slanted shapes covered lit walls and floors. In the scene the lighting plane is relayed (shifted by
    the relay, as in BYOND): the middle of the screen light's ring must be the grey backdrop, and the black squares
    are at the lights' own tiles, 2,4 and 4,2."""
    from PIL import Image
    odh("scene", case, 400, 400, "--od-only", "--wait", 2, "--shot")
    png = OUT / f"scene_{case}_od.png"
    im = Image.open(png).convert("RGB")
    fails = []
    ring = boxes(png, {"ring": "#C0C0C0"}).get("ring")
    if not ring:
        fails.append(f"{case}: no light ring (#C0C0C0) drawn")
    else:
        got = im.getpixel(((ring[0] + ring[2]) // 2, (ring[1] + ring[3]) // 2))
        if max(abs(a - 128) for a in got) > 3:
            fails.append(f"{case}: middle of the light ring is {got}, want the grey backdrop (128, 128, 128)")
    tile = 361 / 7
    for tx, ty in ((1, 3), (3, 1)):
        got = im.getpixel((round(19 + (tx + 0.5) * tile), round(31 + 361 - (ty + 0.5) * tile)))
        if max(got) > 3:
            fails.append(f"{case}: no black square at {tx + 1},{ty + 1} ({got})")
    return fails


def run_outlines(case, golden):
    """T36/T51/T52 (scenes/outlines; BYOND 516 recorded, map zoom 1): outline filters, ring by ring to the right of a
    12 px square. OD gave a full outline next to any pixel with alpha (a drop shadow's tail got a 6 px hard ring:
    TGMC's jump shadow and xeno sprites' soft shadows looked outlined, "extra big") and drew size N in one ring of
    samples at N px (a half alpha size 2 was 0.5, 0.5; BYOND 0.75, 0.5). Each want is the colours of the first pixels
    past the square's right edge (OD window sized for a 1:1 map)."""
    from PIL import Image
    want = {0: ["ff0000", "ffffff"], 1: ["ff0000", "ff0000", "ffffff"], 3: ["ff3f3f", "ff7f7f", "ffffff"],
            7: ["ff0000", "00ff00", "ffffff"], 9: ["ff0000", "00ff00", "0000ff", "ffffff"],
            11: ["cc0000", "e20000", "f27171", "fac4c4", "feeeee", "fffdfd", "ffffff"],
            12: ["ff0000", "cccccc", "e2e2e2", "f2f2f2", "fafafa", "fefefe"], 13: ["ff0000", "ffffff"],
            20: ["ff3f3f", "ff7f7f", "ffffff"]}
    odh("scene", case, 368, 391, "--od-only", "--wait", 2, "--shot")
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    px = im.load()
    white = [(x, y) for y in range(0, im.size[1]) for x in range(0, im.size[0]) if px[x, y] == (255, 255, 255)]
    left, top = min(p[0] for p in white), min(p[1] for p in white)
    right = max(p[0] for p in white) + 1
    if abs(right - left - 352) > 2:
        return [f"{case}: map is {right - left} px wide, want 352 (1:1)"]
    fails = []
    for n, cols in want.items():
        cx, cy = left + (1 + 2 * (n % 5)) * 32 + 16, top + (1 + 2 * (n // 5)) * 32 + 16
        edge = cx
        while px[edge, cy] in ((32, 96, 192), (143, 48, 96)) and edge < cx + 12:
            edge += 1
        got = ["%02x%02x%02x" % px[edge + i, cy] for i in range(len(cols))]
        bad = [i for i, (g, w) in enumerate(zip(got, cols))
               if max(abs(int(g[k:k + 2], 16) - int(w[k:k + 2], 16)) for k in (0, 2, 4)) > 12]
        if bad:
            fails.append(f"{case}: case {n} rings {got}, BYOND {cols}")
    return fails


def chat_rings(png, floor=(0x3c, 0x46, 0x50)):
    """Median colours of the 4 px left of each text row's first outline pixel (map zoom 2: two 1 px rings), over the
    floor only."""
    from PIL import Image
    im = Image.open(png).convert("RGB")
    px = im.load()
    rings = [[], [], [], []]
    for y in range(im.size[1]):
        start = next((x for x in range(im.size[0]) if px[x, y] == floor), None)
        x = start and next((x for x in range(start, im.size[0]) if max(px[x, y]) < 24), None)
        if not x or px[x - 6, y] != floor or px[x - 7, y] != floor or x + 6 >= im.size[0] or \
                all(max(px[x + i, y]) < 24 for i in range(6)):  # the window's black edge, not text
            continue
        for i in range(4):
            rings[i].append(px[x - 4 + i, y])
    if not rings[0]:
        return None
    return ["%02x%02x%02x" % tuple(sorted(c[k] for c in r)[len(r) // 2] for k in range(3)) for r in rings]


def map_grid(png, zoom, floor):
    """The map's pixels (one sample in the middle of each zoom x zoom block), found by the floor colour's box."""
    from PIL import Image
    im = Image.open(png).convert("RGB")
    px = im.load()
    pts = [(x, y) for y in range(0, im.size[1], 2) for x in range(0, im.size[0], 2) if px[x, y] == floor]
    x0, y0 = min(p[0] for p in pts), min(p[1] for p in pts)
    # The box's edge to the pixel: step back while still floor
    while x0 > 0 and px[x0 - 1, y0] == floor:
        x0 -= 1
    while y0 > 0 and px[x0, y0 - 1] == floor:
        y0 -= 1
    x1 = max(p[0] for p in pts)
    y1 = max(p[1] for p in pts)
    w, h = (x1 - x0) // zoom + 1, (y1 - y0) // zoom + 1
    return [[px[min(x0 + x * zoom + zoom // 2, im.size[0] - 1), min(y0 + y * zoom + zoom // 2, im.size[1] - 1)]
             for x in range(w)] for y in range(h)]


MTI_MSGS = {"emote": (2, 9), "radio_lang": (6, 9), "tgmc": (2, 7), "between": (6, 7), "big": (2, 5), "wrap": (6, 5),
            "null": (2, 3), "badstate": (6, 3), "only": (2, 1), "small": (6, 1), "emotewrap": (10, 9),
            "bigwrap": (10, 5), "after": (10, 1), "br": (2, 11), "brtext": (6, 11), "bigfirst": (10, 11),
            "emotewrapplain": (10, 7), "bigline2": (10, 3), "smallplain": (2, 13), "emoteplain": (6, 13),
            "smallbig": (10, 13)}
MTI_COLOURS = {"radio": (0xfc, 0xb5, 0x01), "lang": (0x30, 0xc0, 0x30), "text": (0xc9, 0xa0, 0xf0),
               "emotetext": (0xa0, 0xc0, 0xf0), "white": (0xff, 0xff, 0xff)}


def maptexticon_boxes(png):
    """scenes/maptexticon (map zoom 1, floor 303840): per message (MTI_MSGS: its tile), the box of each colour of
    MTI_COLOURS in map px, x from the maptext box's left edge (tile left - 40), y up from the tile bottom."""
    from PIL import Image
    floor = (0x30, 0x38, 0x40)
    im = Image.open(png).convert("RGB")
    px = im.load()
    w, h = im.size
    ys = [y for y in range(h) if px[w // 2, y] == floor]
    if not ys:
        return None
    left = min((x for x in range(w) if px[x, ys[0] + 2] == floor), default=None)
    if left is None:
        return None
    bottom = max(ys) + 1
    res = {}
    for tag, (tx, ty) in MTI_MSGS.items():
        bx0, by0 = left + (tx - 1) * 32 - 40, bottom - (ty - 1) * 32
        found = {}
        for yy in range(max(0, by0 - 40), by0):
            for xx in range(max(0, bx0), min(w, bx0 + 112)):
                c = px[xx, yy]
                for name, ref in MTI_COLOURS.items():
                    if all(abs(a - b) <= 10 for a, b in zip(c, ref)):
                        mx, my = xx - bx0, by0 - 1 - yy
                        b = found.get(name)
                        found[name] = (mx, my, mx, my) if b is None else (
                            min(b[0], mx), min(b[1], my), max(b[2], mx), max(b[3], my))
        res[tag] = found
    return res


def run_maptexticon(case, golden):
    """BUBBER-5 (/tg/ and TGMC runechat put "\\icon[...]" in maptext: emote, radio and language icons; scenes/
    maptexticon, BYOND 516 shot byond.png, map zoom 1; MeasureText results in golden/client_maptexticon.json). Each
    message's icon and text boxes (maptexticon_boxes) must be BYOND's, and each MeasureText height (and the width of
    the ones with no width limit). OD wrote nothing for \\icon of an image or /icon and drew no img in maptext: no
    icons, and MeasureText without them. "br" (an icon, then <br>: BYOND keeps one line) is not checked."""
    want = maptexticon_boxes(SCENES / case / "byond.png")
    want_measure = json.loads((HERE / "golden" / f"client_{case}.json").read_text("utf-8"))["measure"]
    log = SCENES / case / "measure.txt"
    log.unlink(missing_ok=True)
    odh("scene", case, 640, 480, "--od-only", "--wait", 1)
    deadline = time.time() + 15
    text = ""
    while time.time() < deadline and f"MEASURE {list(want_measure)[-1]} " not in text:
        text = log.read_text("utf-8", "replace") if log.exists() else ""
        time.sleep(0.1)
    got_measure = dict(re.findall(r"^MEASURE (\S+) (\S+)$", text, re.M))
    fails = []
    for tag, size in want_measure.items():
        g = got_measure.get(tag)
        wide = tag.startswith("twin_")  # no width limit: BYOND gives the width (with one it gives the limit)
        if g is None or (g if wide else g.split("x")[1]) != (size if wide else size.split("x")[1]):
            fails.append(f"{case}: MeasureText {tag} {g}, BYOND {size}")
    # The icon files come after the text: shoot until the boxes are BYOND's (4 s at most)
    deadline = time.time() + 4
    while True:
        odh("shot", case, "od", "--scene")
        got = maptexticon_boxes(OUT / f"scene_{case}_od.png") or {}
        bad = [t for t in MTI_MSGS if t != "br" and got.get(t) != want[t]]
        if not bad or time.time() > deadline:
            break
        time.sleep(0.3)
    print(f"  {case}: {len(MTI_MSGS) - 1 - len(bad)} of {len(MTI_MSGS) - 1} messages as BYOND, "
          f"{len(want_measure) - len(fails)} of {len(want_measure)} MeasureText results")
    fails += [f"{case}: {t} boxes {got.get(t)}, BYOND {want[t]}" for t in bad]
    return fails


def run_fontcache(case, golden):
    """MISC-45: one client goes from scenes/bubberchat (its skin style names Pixellari, which that scene does not
    have) to boldtext and screentext (which have it). The client kept "no Pixellari" from the first server: their
    Pixellari text was drawn in the default face (boldtext boxes too narrow, screentext's READY moved)."""
    odh("scene", "bubberchat", 640, 480, "--od-only", "--wait", 1)
    return run_boldtext("boldtext", golden) + run_screentext("screentext", golden)


def run_heightfx(case, golden):
    """BUBBER-3 (tg human height, scenes/heightfx; BYOND 516 shot byond.png, map zoom 3): body parts and jumpsuit
    are overlays with displace filters whose map is an /icon from cut.dmi (one 32x32 frame). Per human (medium,
    short, tall, tallest, dwarf) the map pixels that differ from BYOND. OD moved pixels where the map is clear
    (cut.dmi's clear pixels are c0c0c0 with alpha 0: a 1.5 px move): the bodies were smeared and twisted. -D ROWS shows each move."""
    floor = (0x3c, 0x46, 0x50)
    want = map_grid(SCENES / case / "byond.png", 3, floor)
    odh("scene", case, 640, 480, "--od-only", "--wait", 1, "--shot")
    got = map_grid(OUT / f"scene_{case}_od.png", 3, floor)
    if (len(got), len(got[0])) != (len(want), len(want[0])):
        return [f"{case}: map {len(got[0])}x{len(got)} map px, BYOND {len(want[0])}x{len(want)}"]
    names = ["medium", "short", "tall", "tallest", "dwarf"]
    counts = []
    for i in range(5):
        n = 0
        for y in range(len(want)):
            for x in range(32 * i, 32 * i + 32):
                if max(abs(a - b) for a, b in zip(got[y][x], want[y][x])) > 40:
                    n += 1
        counts.append(n)
    print(f"  {case}: map px unlike BYOND per human: " + ", ".join(f"{a} {b}" for a, b in zip(names, counts)))
    return [f"{case}: {a} has {b} map px unlike BYOND (want 6 or less)" for a, b in zip(names, counts) if b > 6]


def run_bubberchat(case, golden):
    """BUBBER-2 (tg runechat, scenes/bubberchat; BYOND 516 shot byond.png, map zoom 2): the runechat plane master's
    "AO" outline (size 2, #04080F20, OUTLINE_SQUARE) is a faint dark band around the text. OD made the outline on the
    plane's premultiplied image as straight colour: the band was lighter and bluer than the floor (a halo)."""
    want = chat_rings(SCENES / case / "byond.png")
    odh("scene", case, 640, 480, "--od-only", "--wait", 1, "--shot")
    got = chat_rings(OUT / f"scene_{case}_od.png")
    print(f"  {case}: rings OD {got}, BYOND {want}")
    if got is None:
        return [f"{case}: no text outline found"]
    bad = [i for i, (g, w) in enumerate(zip(got, want))
           if max(abs(int(g[k:k + 2], 16) - int(w[k:k + 2], 16)) for k in (0, 2, 4)) > 4]
    return [f"{case}: AO rings {got}, BYOND {want}"] if bad else []


def run_clientpixel(case, golden):
    """T46 (TGMC binoculars and scopes: animate(client, pixel_x = 352)): client.pixel_x/y move the view, not the HUD
    (scenes/clientpixel; BYOND recorded, by.png). animate(client, pixel_x = 64, pixel_y = 32, time = 10): the eye
    tile (green) ends 1 tile right of and 2 above the HUD square at 1,1 (magenta), the tile one past the view's east
    edge (yellow) is drawn 4 tiles right of the eye, and a click on it is a click on that turf (14,10). OD did nothing
    with client.pixel_x/y: green 3 right and 3 above, no yellow. Also the far objs of -D FAR (see below)."""
    clicks = HERE.parent / "scenes" / case / "clicks_od.txt"
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        time.sleep(2)  # the animation: 0.5 s wait, 1 s steps
        odh("shot", case, "od", "--scene")
        png = OUT / f"scene_{case}_od.png"
        found = boxes(png, {"eye": "#00C000", "far": "#FFFF00", "hud": "#FF00FF"})
        if "eye" not in found or "hud" not in found:
            return [f"{case}: eye or HUD square not found in the shot"]
        hud = found["hud"]
        size = hud[2] - hud[0] + 1
        def at(b):
            return round((b[0] - hud[0]) / size, 1), round((hud[1] - b[1]) / size, 1)
        if at(found["eye"]) != (1.0, 2.0):
            fails.append(f"{case}: eye tile at {at(found['eye'])} tiles from the HUD square, want (1.0, 2.0)")
        if "far" not in found:
            fails.append(f"{case}: the tile past the view edge (yellow) is not drawn")
        elif at(found["far"]) != (5.0, 2.0):
            fails.append(f"{case}: yellow tile at {at(found['far'])}, want (5.0, 2.0)")
        else:
            # The HUD square's probe place gives the screen scale: probe pixels are map pixels
            s = p.screen()
            h = p.find(s, name="hud")
            if not h:
                fails.append(f"{case}: no hud sprite in the probe screen dump")
            else:
                far = found["far"]
                x = h[0]["x"] + ((far[0] + far[2]) / 2 - hud[0]) * 32 / size
                y = h[0]["y"] + ((far[1] + far[3]) / 2 - hud[1]) * 32 / size
                p.mouse(round(x), round(y), "left")
                deadline = time.time() + 3
                text = ""
                while time.time() < deadline and "click" not in text:
                    text = clicks.read_text("utf-8", "replace") if clicks.exists() else ""
                    time.sleep(0.1)
                if not text.startswith("click 14,10 px 64,32"):
                    fails.append(f"{case}: a click on the yellow tile gave {text.strip() or 'no Click()'}, "
                                 f"want click 14,10 px 64,32")
        # -D FAR, as the binoculars: view 15, pixel_x 352. The server sends the objs 12 to 26 tiles east (8). The
        # engine's PVS square (25 tiles) sent those up to 20 tiles only (5).
        odh("scene", case, 800, 800, "--od-only", "--wait", 1, "-D", "FAR", "--cvar", p.cvar)
        p.wait_ready()
        deadline, n = time.time() + 5, 0
        while time.time() < deadline and n < 8:
            n = len(p.find(p.screen(), name="obj"))
            time.sleep(0.2)
        if n != 8:
            fails.append(f"{case}: -D FAR: {n} far objs drawn, want 8")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_ktshadow(case, golden):
    """T36 (scenes/ktshadow; BYOND recorded): TGMC's jump puts a drop shadow ("#03020781", size up to 4) on the
    human, which is KEEP_TOGETHER. The group image is premultiplied, but the shadow was made as if it were not:
    where the shadow's alpha is small its colour was added whole, a light ring around the jumping mob. BYOND draws
    the shadows as scenes/ktshadow/byond.png (map zoom 1): below each square, every pixel must be within 4 of
    BYOND's (or of a BYOND pixel next to it). Before: +7 (the shadow colour #030207 added) in a ring."""
    from PIL import Image

    def load(png, bottom_margin):
        im = Image.open(png).convert("RGB")
        px = im.load()
        floor = [(x, y) for y in range(0, im.size[1] - bottom_margin, 2) for x in range(0, im.size[0], 2)
                 if px[x, y] == (64, 72, 72)]
        return px, min(p[0] for p in floor), min(p[1] for p in floor)

    odh("scene", case, 368, 391, "--od-only", "--wait", 2, "--shot")
    od, ol, ot = load(OUT / f"scene_{case}_od.png", 0)
    by, bl, bt = load(SCENES / case / "byond.png", 60)
    fails = []
    for tx, ty in ((2, 4), (6, 4), (2, 7), (6, 7)):  # below the squares at 3,6 7,6 3,3 7,3
        worst, at = 0, None
        for dy in range(10, 44):
            for dx in range(-24, 24):
                x, y = tx * 32 + 16 + dx, ty * 32 + 16 + dy
                a = od[ol + x, ot + y]
                d = min(max(abs(i - j) for i, j in zip(a, by[bl + x + ex, bt + y + ey]))
                        for ex in (-1, 0, 1) for ey in (-1, 0, 1))
                if d > worst:
                    worst, at = d, (dx, dy, a)
        if worst > 4:
            fails.append(f"{case}: shadow of the square near the square at {tx + 1},{10 - ty} is {worst} off BYOND at {at}")
    return fails


def run_mugshot(case, golden):
    """T2 (TGMC Send Order: the leader's mugshot in the screen text is not drawn; scenes/mugshot, BYOND byond.png).
    The mugshot is a KEEP_TOGETHER copy of the mob, scaled 3, with an alpha mask from its own overlay's render
    target. OD rounded the group texture up on one side only, so the main icon was off its centre by up to 64 px;
    the mask goes on the centre and missed it: C was not drawn. The masked rect (63x54 icon px, about 117x100 here)
    is where BYOND has it. Not the same: BYOND masks only the copy's own icon and draws its overlay (the head)
    unmasked, under it; OD masks the whole group (TGMC: the bust with its clothes)."""
    from PIL import Image
    odh("scene", case, 576, 576, "--od-only", "--wait", 2, "--shot")
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    fails = []
    box = (90, 340, 185, 425)
    region = im.crop(box)
    px = region.load()
    drawn = sum(1 for x in range(region.width) for y in range(region.height) if px[x, y] in ((0, 255, 0), (255, 128, 0)))
    share = drawn / (region.width * region.height)
    if share < 0.9:
        fails.append(f"{case}: mugshot C covers {share:.0%} of {box}, want 90% or more")
    for name, xy, want in (("A", (107, 166), (255, 128, 0)), ("B", (344, 140), (255, 128, 0)),
                           ("floor", (300, 250), (64, 96, 128))):
        got = im.getpixel(xy)
        if max(abs(a - b) for a, b in zip(got, want)) > 3:
            fails.append(f"{case}: {name} at {xy} is {got}, want {want}")
    return fails


def track(p, icon_state, ms):
    """Probe "track": [(ms, [pixel_y of each entity with the icon_state, left to right])] of each frame for ms"""
    old = p.timeout
    p.timeout = ms / 1000 + 10
    try:
        rows = p.send("track", icon_state, ms)["rows"]
    finally:
        p.timeout = old
    return [(r[0], r[1:]) for r in rows]


def run_animstart(case, golden):
    """When an animate() starts (scenes/animstart): the dot jumps to 0 and goes up 32 px in 1 s, at fps 20. OD started
    the clock at the tick the event came in; the first frame that drew it was a tick (50 ms) later, so the move was
    50 ms on at the frame that showed the jump and ended 50 ms early. BYOND's easing film
    (regress/golden/client_easing.json) fits a start half a tick (25 ms) before that frame: the steep ends of ELASTIC,
    BACK and BOUNCE with EASE_IN match it there, and were early by about a quarter tick a side either way. That film was
    at client.fps 20. At 100 BYOND starts one frame before it, so here at 60 it's 17 ms. The start
    is found from the frames that move (pixel_y is whole pixels, so +0.5 px), so frame times do not matter."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        p.wait_ready()
        rows = track(p, "dot", 3200)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    leads = []
    for i in range(1, len(rows)):
        # The jump: the first frame back near the bottom (old OD drew no frame at 0: it was already a tick in)
        if rows[i - 1][1][0] >= 16 and rows[i][1][0] <= 8:
            jump = rows[i][0]
            moving = [(t, ys[0]) for t, ys in rows[i:] if 0 < ys[0] < 32 and t - jump < 1100]
            if len(moving) > 20:
                start = sum(t - (y + 0.5) / 32 * 1000 for t, y in moving) / len(moving)
                leads.append(jump - start)
    if not leads:
        return [f"{case}: no move seen in 3.2 s"]
    # A frame is 17 ms. Positions are read in whole pixels, which take 31 ms each here. Animated offsets round to the
    # nearest pixel, so a correct start reads 32 to 42.
    # Old OD: 65 and more; a whole tick later: 15 to 30. BYOND's film (case easing) fits OD's timing to 2 ms.
    print(f"  {case}: the move started {[round(x) for x in leads]} ms before the frame that showed the jump")
    bad = [round(x) for x in leads if not 29 <= x <= 55]
    if bad:
        return [f"{case}: the move started {bad} ms before the frame that showed the jump, want 32 to 42"]
    return []


def run_drive_case(case, golden, size, keys_of, od_cvar, same=lambda key, got, want: got == want):
    """Shared by cmdbar and menukeys: --golden records BYOND with the scene's drive.py (real keys; a run whose keys
    were refused writes nothing), then OD runs the same driver. Lines "N name=<json>" are compared with the golden
    entries that exist; the others are listed as not checked."""
    drive = HERE.parent / "scenes" / case / "drive.py"
    golden_file = HERE / "golden" / f"client_{case}.json"

    def clean():
        # A go.txt left by a stopped run is read at login and notes its "N ready" first: the driver then typed that
        # step's keys before the scene changed its step (cmdbar step 40, HARNESS-9). An old events file has "login".
        for name in ("go.txt", "go.tmp", "events_od.txt", "events_byond.txt"):
            (drive.parent / name).unlink(missing_ok=True)

    def parse(out):
        return {f"{m.group(1)} {m.group(2)}": json.loads(m.group(3))
                for m in re.finditer(r"^(\d+) (\w+)=(.*?)\s*$", out, re.M) if m.group(2) in keys_of}

    if golden:
        clean()
        odh("scene", case, *size, "--by-only", "--wait", 1)
        r = subprocess.run([sys.executable, "-I", str(drive), "by"], capture_output=True, text=True, encoding="utf-8")
        odh("stop", "scene")
        print(r.stdout[-3000:] + r.stderr[-1500:])
        if r.returncode or "done in" not in r.stdout:
            return [f"{case}: BYOND recording failed (exit {r.returncode}); golden NOT written"]
        golden_file.write_text(json.dumps(parse(r.stdout), indent=1), "utf-8")
    want = json.loads(golden_file.read_text("utf-8")) if golden_file.exists() else {}
    # Not recorded on BYOND yet: what OD does by an inference (golden/client_<case>_assumed.json). The recording wins.
    assumed_file = HERE / "golden" / f"client_{case}_assumed.json"
    assumed = json.loads(assumed_file.read_text("utf-8")) if assumed_file.exists() else {}
    # The user's word where a recording missed something (golden/client_<case>_user.json): it wins over both
    user_file = HERE / "golden" / f"client_{case}_user.json"
    user = json.loads(user_file.read_text("utf-8")) if user_file.exists() else {}
    want = {k: v for k, v in want.items() if k not in user}
    assumed = {**assumed, **user}
    clean()
    odh("scene", case, *size, "--od-only", "--wait", 1, "--cvar", od_cvar)
    r = subprocess.run([sys.executable, "-I", str(drive), "od"], capture_output=True, text=True, encoding="utf-8")
    got = parse(r.stdout)
    if not got:
        return [f"{case}: driver gave no results: {(r.stdout + r.stderr)[-300:]}"]
    fails = []
    for k, w in {**assumed, **want}.items():
        if not same(k, got.get(k), w):
            source = "BYOND" if k in want else "the user's word" if k in user else "assumed, not recorded on BYOND"
            fails.append(f"{case}: step {k}: {json.dumps(got.get(k))} ({source} {json.dumps(w)})")
    lacking = sorted((k for k in got if k not in want and k not in assumed), key=lambda k: (int(k.split()[0]), k))
    if lacking:
        print(f"  {case}: not checked, no BYOND golden yet: {', '.join(lacking)}")
    return fails


def run_cmdbar(case, golden):
    """The command bar (scenes/cmdbar/drive.py): what Space, Tab and Enter do to a typed verb prefix, its case and
    hyphens, arguments, and which verbs run. Checked against BYOND's recording (golden/client_cmdbar.json) where
    it exists, else against golden/client_cmdbar_assumed.json (not recorded on BYOND). The completion list ("list":
    entries and highlighted index) is the user's word (golden/client_cmdbar_user.json): Space or Tab with more
    than one match opens it; the 2026-12-02 recording saw no list (it is a popup window on BYOND) and its step 30
    (Down, Enter) is replaced there."""
    return run_drive_case(case, golden, (640, 480), ("text", "calls", "list"), Probe("odprobe").cvar)


def run_menukeys(case, golden):
    """Keys in the right-click menu (scenes/menukeys/drive.py): letters, arrows, Enter, Esc. BYOND's menu is a native
    Windows menu; OD's took no keys. Checked against BYOND's recording (golden/client_menukeys.json) where it exists,
    else against Windows menu rules (golden/client_menukeys_assumed.json, not recorded on BYOND). BYOND draws the
    entries of the first menu itself, so the recording has no names for them: only their count is compared.
    The letter steps of the 2026-12-02 recording are not in the golden: they showed no effect of letters in the first
    menu, but the user sees letters select there on BYOND. Every letter, W, A, S and D too, goes to the menu and
    the game gets no key ("keys") while it is open, also for a letter no entry starts with (T31, the user's
    choice); after Esc the game gets keys again. Letters reach the menu only while the OS text input is on.
    Steps 42-47 (golden/client_menukeys_user.json, the user's word of 2026-12-08): with the mouse on an entry whose
    verbs are open, letters go to the verbs."""
    def same(key, got, want):
        if key.endswith(" menus") and got and want and all(i == "" for i in want[0]["items"]):
            got = [{**got[0], "items": [""] * len(got[0]["items"])}] + got[1:]
        return got == want

    return run_drive_case(case, golden, (400, 400), ("menus", "calls", "keys"), Probe("odprobe").cvar, same)


def mobswap_scene():
    """The scenes/mobswap folder with its 16 icon files made (they are not in git)"""
    scene = HERE.parent / "scenes" / "mobswap"
    if not (scene / "o16.dmi").exists():
        subprocess.run([sys.executable, "-I", str(scene / "mkicons.py")], check=True, capture_output=True)
    return scene


def mobswap_overlays(scene, limit, *server_cvars, before_go=None):
    """Run scenes/mobswap, swap into the body with 16 overlays and return [(seconds, overlays with a texture)] at
    each change, up to all 16 or `limit` seconds. before_go(probe) runs after the first frame, before the swap."""
    # A go.txt left from an earlier run swaps the body before the clock starts
    (scene / "go.txt").unlink(missing_ok=True)
    p = Probe("odprobe")
    odh("scene", "mobswap", 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar,
        *sum((["--server-cvar", c] for c in server_cvars), []))
    seen = []
    p.wait_ready()
    if before_go:
        before_go(p)
    (scene / "go.txt").write_text("1", "utf-8")
    t0 = time.time()
    while time.time() - t0 < limit:
        # A sprite with no texture yet has no width
        n = len({x["icon_state"] for x in p.screen()["sprites"] if x.get("w") and re.fullmatch(r"s\d\d", x.get("icon_state") or "")})
        if n and (not seen or seen[-1][1] != n):
            seen.append((round(time.time() - t0, 2), n))
        if n == 16:
            break
    return seen


def mobswap_cold():
    """Deletes the 16 icon files of scenes/mobswap from the client's disk cache (only those). Returns their cache paths."""
    scene = mobswap_scene()
    cache = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "OpenDream" / "RscCache"
    paths = []
    for n in range(1, 17):
        data = (scene / f"o{n:02}.dmi").read_bytes()
        paths.append(cache / hashlib.blake2b(data, digest_size=32).hexdigest().upper())
        paths[-1].unlink(missing_ok=True)
    return paths


LAG = ("net.fakelagmin=0.05", "net.fakeloss=0.01")


def run_coldrsc(case, golden):
    """First download of resource files over a link with latency (scenes/mobswap, none of the 16 files of about
    430 KB in the cache; the server delays its packets 50 ms and drops 1 %; no preload). The files went on one
    reliable channel with 64 packets in flight per round trip: about 44 KB each 50 ms, 12 s for the 6.9 MB. The
    resource channels (opendream.resource_channels) take about 2 s. The body must show whole: OD drew each overlay
    when its file came (4, 6, 8, 9, 13, 16 over a second); BYOND does not draw an atom in pieces.
    With the preload off, the probe must give no preload files left: it gave all 16 for ever."""
    scene = mobswap_scene()
    mobswap_cold()
    limit = 5
    preload = {}

    def check_preload(p):
        preload.update(p.send("status").get("preload") or {})

    try:
        seen = mobswap_overlays(scene, limit, *LAG, "opendream.preload_rate=0", before_go=check_preload)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: preload {preload}; overlays seen (s, count): {seen}")
    if preload.get("files_left"):
        return [f"{case}: preload off, but the probe gives {preload['files_left']} files left to preload"]
    if not seen or seen[-1][1] != 16:
        return [f"{case}: the 16 files did not come in {limit} s over 50 ms latency: {seen}"]
    if seen[0][1] != 16:
        return [f"{case}: the body was drawn in pieces: {seen}"]
    return []


def run_iconwait(case, golden):
    """A look whose icon files do not come in opendream.icon_wait seconds (here 0.3 s; files of scenes/mobswap cold,
    50 ms lag, no preload) is drawn without them, then each part as its file comes: an atom never waits for ever."""
    scene = mobswap_scene()
    mobswap_cold()
    holder = {}

    def short_wait(p):
        holder["p"] = p
        p.set_cvar("opendream.icon_wait", 0.3)

    try:
        seen = mobswap_overlays(scene, 5, *LAG, "opendream.preload_rate=0", before_go=short_wait)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    finally:
        if "p" in holder:  # the client is kept for the next cases
            holder["p"].set_cvar("opendream.icon_wait", 4)
    print(f"  {case}: overlays seen (s, count): {seen}")
    if not seen or seen[-1][1] != 16:
        return [f"{case}: the 16 files did not come in 5 s: {seen}"]
    if seen[0][1] == 16 or seen[0][0] > 2.0:
        return [f"{case}: the body was not drawn in part after the 0.3 s wait: {seen}"]
    return []


def run_preload(case, golden):
    """Preload (opendream.preload_rate): none of the 16 files of scenes/mobswap in the cache, 50 ms latency. The
    client gets the files it does not have in the background after connect, as BYOND does. When the swap comes
    after the preload, the files are on disk and the body is whole at once."""
    scene = mobswap_scene()
    paths = mobswap_cold()
    info = {}

    # Done when no file is left to come. files_done counts only files this client wrote to the cache: a write that
    # fails because another test client writes the same file to the shared cache is not counted (HARNESS-5: "did not
    # finish" with files_left 0). The files on disk are checked below.
    def wait_preload(p):
        t0 = time.time()
        while time.time() - t0 < 15:
            info.update(p.send("status").get("preload") or {})
            if info.get("files_left") == 0 and info.get("bytes_left") == 0:
                return
            time.sleep(0.1)

    try:
        seen = mobswap_overlays(scene, 5, *LAG, before_go=wait_preload)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: preload {info}; overlays seen (s, count): {seen}")
    fails = []
    if info.get("files_left") != 0:
        fails.append(f"{case}: the preload did not finish in 15 s: {info}")
    elif info.get("files_done", 0) < 16:
        print(f"  {case}: {16 - info.get('files_done', 0)} preload files not written by this client (cache shared?)")
    missing = [p.name for p in paths if not p.exists()]
    if missing:
        fails.append(f"{case}: {len(missing)} of the 16 files are not in the cache after the preload")
    # Whole in the first look, soon. With no preload (the fault) the body is whole at 2.4-2.55 s; with it 0.3 s on
    # a quiet machine, 0.62-1.12 s with 24 busy processes (HARNESS-5). So 1.5, not 0.5.
    if not seen or seen[0][1] != 16 or seen[0][0] > 1.5:
        fails.append(f"{case}: the body was not whole at once after the preload: {seen}")
    return fails


def run_preloadbusy(case, golden):
    """A file needed now while the preload is busy: preload at 512 KB/s (the 6.9 MB of scenes/mobswap take about
    14 s), 50 ms latency, the swap at once. The files the body needs are asked for and must come as without a
    preload (about 2 s), not behind the preload."""
    scene = mobswap_scene()
    mobswap_cold()
    limit = 6
    try:
        seen = mobswap_overlays(scene, limit, *LAG, "opendream.preload_rate=512")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: overlays seen (s, count): {seen}")
    if not seen or seen[-1][1] != 16 or seen[-1][0] > 4:
        return [f"{case}: the body's files did not come in 4 s while the preload ran: {seen}"]
    return []


def preload_rate(p, seconds):
    """KB/s of the preload in its first `seconds`, or until done (probe status: its clock starts at the request)"""
    t0 = time.time()
    info = {}
    while time.time() - t0 < 10 + seconds:
        info = p.send("status").get("preload") or {}
        if info.get("seconds", 0) >= seconds or (info.get("files_done") and info.get("files_left") == 0):
            return info.get("bytes_done", 0) / 1024 / info["seconds"], info
        time.sleep(0.05)
    return None, info


def run_preloadtotal(case, golden):
    """The preload's cap for all clients together (opendream.preload_rate_total): here 512 KB/s, the cap per client
    2048. With only the cap per client, 50 players at round start got 100 MB/s. One client must get 512 KB/s (files
    in its first 2.5 s), not 2048. The split between clients: Content.Tests PreloadSchedulerTests."""
    scene = mobswap_scene()
    mobswap_cold()
    got = {}

    def measure(p):
        got["rate"], got["info"] = preload_rate(p, 2.5)

    try:
        mobswap_overlays(scene, 0, "opendream.preload_rate=2048", "opendream.preload_rate_total=512",
                         before_go=measure)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    finally:
        # The client still writes files to the cache: the next case must find it cold
        odh("stop", "scene")
    print(f"  {case}: {got}")
    if got.get("rate") is None:
        return [f"{case}: the preload did not start: {got}"]
    if got["rate"] > 1024:
        return [f"{case}: the preload got {got['rate']:.0f} KB/s, over the 512 KB/s for all clients"]
    return []


def run_preloadslow(case, golden):
    """A client on a link slower than the preload rate (scenes/mobswap cold; 300 ms latency: 4 windows of 64
    packets each round trip; preload 8192 KB/s). The server queued the files at its rate, and held them in memory
    until the link took them: TGMC's 119 MB at 2 MB/s for a client with less. Now a preload file goes only on a
    channel with no file waiting for its window: about 2 files a channel on the way. The files sent by the server
    (net.send_stats, written each second) less those the client has must stay at 10 or less, up to the time the
    server has sent all 16 (it was 13 at once)."""
    scene = mobswap_scene()
    mobswap_cold()
    stats = HERE.parent / "out" / "scene_send_stats.txt"
    stats.unlink(missing_ok=True)
    got = {"queued": 0}

    def measure(p):
        stats = got["stats"]
        t0 = time.time()
        while time.time() - t0 < 30:
            info = p.send("status").get("preload") or {}
            try:
                sent = next((int(l.split("\t")[1]) for l in stats.read_text("utf-8").splitlines()
                             if l.startswith("MsgResource\t")), 0)
            except (OSError, ValueError):
                sent = 0
            got["queued"] = max(got["queued"], sent - info.get("files_done", 0))
            got["last"] = (round(time.time() - t0, 1), sent, info)
            if sent >= 16 or (info.get("files_done") and info.get("files_left") == 0):
                return
            time.sleep(0.05)

    for attempt in range(2):
        # Its own file each time: the stopped server can still write the last one
        got["stats"] = stats.with_name(f"scene_send_stats_{attempt}.txt")
        got["stats"].unlink(missing_ok=True)
        try:
            mobswap_overlays(scene, 0, "opendream.preload_rate=8192", "opendream.preload_rate_total=0",
                             "net.fakelagmin=0.3", f"net.send_stats={got['stats']}", before_go=measure)
        except ProbeError as e:
            return [f"{case}: probe: {e}"]
        finally:
            odh("stop", "scene")
        print(f"  {case}: { {k: v for k, v in got.items() if k != 'stats'} }")
        # "At the client" is when the client has written the file: a client slowed by other work on the machine
        # counts files late (HARNESS-5: 11 once). The fault (all sent at once) gives 13 or more each time.
        if attempt == 0 and 10 < got["queued"] < 13:
            print(f"  {case}: {got['queued']} queued, near the limit: measured again once (machine load?)")
            mobswap_cold()
            got.clear()
            got["queued"] = 0
            continue
        break
    if "last" not in got or got["last"][1] < 16 and got["last"][2].get("files_left") != 0:
        return [f"{case}: the preload was not done in 30 s"]
    if got["queued"] > 10:
        return [f"{case}: {got['queued']} files sent and not at the client yet: the server held them queued"]
    return []


def run_preloadresume(case, golden):
    """A client that leaves during its preload and rejoins only requests the files it's missing"""
    scene = mobswap_scene()
    paths = mobswap_cold()
    got = {}

    def join(p, deadline):
        while True:
            try:
                p.send("connect", scene_state().get("scene_od_port"))
                break
            except ProbeError:
                if time.time() > deadline:
                    raise
                time.sleep(0.1)

    def resume(p):
        p.send("disconnect")
        mobswap_cold()
        join(p, time.time() + 15)
        t0 = time.time()
        while time.time() - t0 < 10:
            info = p.send("status").get("preload") or {}
            if info.get("files_done", 0) >= 4:
                break
            time.sleep(0.05)
        log_from = server_log().stat().st_size
        p.send("disconnect")
        got["left_at_disconnect"] = info
        deadline = time.time() + 15
        join(p, deadline)
        got["on_disk"] = sum(x.exists() for x in paths)
        while time.time() < deadline:
            info = p.send("status").get("preload") or {}
            if info.get("files_left") == 0 and info.get("files_done"):
                break
            time.sleep(0.1)
        got["after"] = info
        got["stopped"] = b"stopped: the client left" in server_log().read_bytes()[log_from:]

    try:
        mobswap_overlays(scene, 0, "opendream.preload_rate=1024", before_go=resume)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    finally:
        odh("stop", "scene")
    print(f"  {case}: {got}")
    fails = []
    if not got.get("stopped"):
        fails.append(f"{case}: no 'stopped' in the server log: the left client's preload was kept")
    after = got.get("after") or {}
    if after.get("files_left") != 0 or after.get("files_done") != 16 - got.get("on_disk", 0):
        fails.append(f"{case}: after the join {after}, {got.get('on_disk')} of the 16 files were on disk")
    if got.get("on_disk", 0) < 4:
        fails.append(f"{case}: {got.get('on_disk')} files on disk when the client left: want 4 or more")
    return fails


def run_mobswap(case, golden):
    """A change of body (scenes/mobswap): the new body has 16 overlays, each from an icon file of about 400 KB. OD
    got each file over the network again in each session (about 80 ms a file on localhost), so the body showed
    its overlays one by one (the user saw it over a second on TGMC, on a ctrl-click spawn as an admin). The client
    now keeps resources on disk by hash, as BYOND does. Here 15 of the files are in the cache and one is not: the
    15 must show together, the last one after its download, and it must be in the cache afterwards. The server
    sends the hashes of its files at connect; a cached file in no server's list must be deleted then."""
    scene = HERE.parent / "scenes" / case
    if not (scene / "o16.dmi").exists():
        subprocess.run([sys.executable, "-I", str(scene / "mkicons.py")], check=True, capture_output=True)
    cache = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "OpenDream" / "RscCache"
    cache.mkdir(parents=True, exist_ok=True)
    cached = {}
    for n in range(1, 17):
        data = (scene / f"o{n:02}.dmi").read_bytes()
        cached[n] = cache / hashlib.blake2b(data, digest_size=32).hexdigest().upper()
        if n < 16:
            cached[n].write_bytes(data)
    cached[16].unlink(missing_ok=True)
    # A file that no server uses: the client deletes it when the server's list of hashes comes
    unused = cache / hashlib.blake2b(b"mobswap: no server uses this", digest_size=32).hexdigest().upper()
    unused.write_bytes(b"x" * 9000)
    try:
        seen = mobswap_overlays(scene, 6)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: overlays seen (s, count): {seen}")
    if not seen or seen[-1][1] != 16:
        return [f"{case}: the body never showed its 16 overlays: {seen}"]
    fails = []
    if seen[0][1] < 15:
        fails.append(f"{case}: the 15 cached overlays came in steps over {seen[-1][0] - seen[0][0]:.2f} s: {seen}")
    if not cached[16].exists():
        fails.append(f"{case}: the downloaded file is not in the cache ({cached[16].name})")
    if unused.exists():
        fails.append(f"{case}: a cached file that no server uses was not deleted")
    if not all(cached[n].exists() for n in range(1, 16)):
        fails.append(f"{case}: cached files that the server uses were deleted")
    return fails


def run_bodyswap(case, golden):
    """A change of body (scenes/mobswap, the 16 icon files in the disk cache): in the frame the view goes to the new
    body, the body must be drawn whole and its HUD of 450 screen objects all there, and the body must glide on its
    first step (one tick after the swap). OD drew the body not at all for some frames (its look came a tick after its
    state: TGMC's new HUD sent one message per screen object, and the looks waited behind them), the HUD over several
    frames, the overlays a frame late (each icon file asked for when first drawn), and a step in those frames jumped."""
    scene = mobswap_scene()
    cache = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "OpenDream" / "RscCache"
    cache.mkdir(parents=True, exist_ok=True)
    for n in range(1, 17):
        data = (scene / f"o{n:02}.dmi").read_bytes()
        cached = cache / hashlib.blake2b(data, digest_size=32).hexdigest().upper()
        if not cached.exists():
            cached.write_bytes(data)
    (scene / "go.txt").unlink(missing_ok=True)
    p = Probe("odprobe", timeout=20)
    odh("scene", "mobswap", 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    p.wait_ready()
    import threading
    watch = {}
    t = threading.Thread(target=lambda: watch.update(p.framewatch(300)))
    t.start()
    time.sleep(0.2)
    (scene / "go.txt").write_text("1", "utf-8")
    t.join()
    # "<ms> eye <uid> at <x>,<y> self <drawn>/<all> screen <drawn>/<all> ..."
    rows = []
    for line in watch.get("detail") or []:
        m = re.match(r"(\d+) eye (\d+) at ([\d.-]+),([\d.-]+) self (\d+)/(\d+) screen (\d+)/(\d+)", line)
        if m:
            rows.append((int(m[1]), int(m[2]), float(m[3]), float(m[4]), int(m[5]), int(m[6]), int(m[7])))
    if not rows:
        return [f"{case}: no frames watched"]
    swap = next((i for i, r in enumerate(rows) if r[1] != rows[0][1]), None)
    if swap is None:
        return [f"{case}: the view did not go to the body in {rows[-1][0]} ms"]
    after = rows[swap:]
    hud = after[-1][6]
    first = after[0]
    # The body, its 16 overlays and the status image over it
    whole = after[-1][4]
    print(f"  {case}: first frame in the body: self {first[4]}/{first[5]} (at the end {whole}), HUD {first[6]} of {hud}")
    fails = []
    if whole != 18 or first[4] != whole or first[5] != whole:
        fails.append(f"{case}: the body was not drawn whole in the first frame: {first[4]} of {first[5]} sprites (want 18, at the end {whole})")
    short = [(r[0] - first[0], r[6]) for r in after if r[6] < hud]
    if hud < 450 or short:
        fails.append(f"{case}: the HUD ({hud} drawn at the end, want 450) was not whole from the first frame: {short[:6]}")
    # The first step goes from x 4 to 5: frames drawn on the way
    xs = [r[2] for r in after]
    end = next((i for i, x in enumerate(xs) if x >= 5.0), len(xs))
    gliding = [x for x in xs[:end] if 4.0 < x < 5.0]
    print(f"  {case}: frames on the way of the first step: {len(gliding)}")
    if len(gliding) < 3:
        fails.append(f"{case}: the first step did not glide: x went {xs[:40]}")
    # The steps are client.Move() calls: each gives what mob.Move() gave, 32 for a step (BYOND scene run); OD gave null
    events = (scene / "events_od.txt").read_text("utf-8", "replace") if (scene / "events_od.txt").exists() else ""
    moves = re.search(r"moves (\S*)", events)
    if not moves or moves[1] != "32,32,32,32":
        fails.append(f"{case}: client.Move() gave {moves[1] if moves else 'nothing'}, want 32,32,32,32")
    return fails


def run_agentswap(case, golden):
    """T30, TGMC's spatial agent (an admin's ctrl-shift click on the own ghost): a new body on the same tile gets the
    key, and the old mob is deleted in the same tick (scenes/mobswap, agent.txt; the body's icon is made at runtime,
    as TGMC's human body icons; 50 ms server lag). BYOND (TGMC tour step spatial_agent, film): the finished body shows
    in the next frame. OD drew no mob for some frames: the old one was gone, the new one's look not there yet (TGMC
    tour at 50 ms lag: 5 frames, 140 ms, the new body's looks came 3 ticks after its state). Here the new look waits
    for an icon file that is not on disk (o16.dmi, no preload). Now the old mob stays drawn until the new one can be
    drawn."""
    scene = mobswap_scene()
    cache = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "OpenDream" / "RscCache"
    cache.mkdir(parents=True, exist_ok=True)
    for n in range(1, 17):
        data = (scene / f"o{n:02}.dmi").read_bytes()
        cached = cache / hashlib.blake2b(data, digest_size=32).hexdigest().upper()
        if n == 16:
            cached.unlink(missing_ok=True)
        elif not cached.exists():
            cached.write_bytes(data)
    (scene / "agent.txt").unlink(missing_ok=True)
    p = Probe("odprobe", timeout=20)
    odh("scene", "mobswap", 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar, "--server-cvar", "net.fakelagmin=0.05",
        "--server-cvar", "opendream.preload_rate=0")
    p.wait_ready()
    import threading
    watch = {}
    t = threading.Thread(target=lambda: watch.update(p.framewatch(800)))
    t.start()
    time.sleep(0.2)
    (scene / "agent.txt").write_text("1", "utf-8")
    t.join()
    rows = []
    for line in watch.get("detail") or []:
        m = re.match(r"(\d+) eye (\d+) at \S+ self (\d+)/\d+", line)
        held = re.search(r" held (\d+)", line)
        if m:
            rows.append((int(m[1]), int(m[2]), int(m[3]), int(held[1]) if held else 0))
    if not rows:
        return [f"{case}: no frames watched"]
    swap = next((i for i, r in enumerate(rows) if r[1] != rows[0][1]), None)
    if swap is None:
        return [f"{case}: the view did not go to the new body in {rows[-1][0]} ms"]
    after = rows[swap:]
    # Also frames before the eye change: the old mob can leave the map a frame before the client takes the new body
    empty = [r[0] - after[0][0] for r in rows if r[2] == 0 and r[3] == 0]
    shown = next((r[0] - after[0][0] for r in after if r[2] > 0), None)
    if os.environ.get("AGENTSWAP_DEBUG"):
        for r in rows[max(swap - 5, 0):swap + 40]:
            print("   ", r)
    print(f"  {case}: before the swap self {rows[swap - 1][2] if swap else '?'}; new body drawn after {shown} ms; "
          f"frames with no mob: {len(empty)} {empty[:10]}")
    fails = []
    if shown is None:
        fails.append(f"{case}: the new body was never drawn")
    if empty:
        fails.append(f"{case}: {len(empty)} frames with no mob after the swap (ms from the swap: {empty[:10]})")
    return fails


def run_clientlog(case, golden):
    """MISC-28: the client writes its log to a file a player can send (logs/client.log in the user data; here a
    folder of the slot's own). The log of the run before is kept as client.prev.log. The file holds no line the
    console does not show. OD wrote the log to the console only."""
    import shutil
    folder = OUT / slot_name("clientlog")
    shutil.rmtree(folder, ignore_errors=True)
    folder.mkdir(parents=True)
    (folder / "client.log").write_text("old run\n", "utf-8")
    console = OUT / "scene_od_client.log"
    # A client of its own: the file is opened at the client's start
    SCENE_CVARS.extend(["--cvar", "log.client_file=true", "--cvar", f"log.client_file_dir={folder}"])
    try:
        odh("scene", "loginmob", 400, 300, "--od-only", "--wait", 0)
    finally:
        del SCENE_CVARS[-4:]
    log = folder / "client.log"
    text = ""
    end = time.time() + 5
    while time.time() < end:  # Info lines reach the file within a second (written at the next line after that)
        text = log.read_text("utf-8", "replace") if log.exists() else ""
        if "Runlevel changed to: InGame" in text:
            break
        time.sleep(0.1)
    fails = []
    if not log.exists():
        return [f"{case}: no {log}"]
    prev = folder / "client.prev.log"
    if not prev.exists() or prev.read_text("utf-8") != "old run\n":
        fails.append(f"{case}: the log of the run before is not kept as client.prev.log")
    if "Client log file:" not in text or "Runlevel changed to: InGame" not in text:
        fails.append(f"{case}: client.log lacks the start lines: {text[:300]!r}")
    shown = set(console.read_text("utf-8", "replace").splitlines())
    # "2026-12-08 10:11:12.345 [INFO] sawmill: text" in the file, "[INFO] sawmill: text" on the console
    extra = [ln for ln in text.splitlines() if ln[:4].isdigit() and ln[24:] not in shown]
    if extra:
        fails.append(f"{case}: {len(extra)} file lines the console does not show, first: {extra[0][:150]!r}")
    return fails


def run_madeicon(case, golden):
    """T30: TGMC makes each new body's icons with DM code (Blend): a new resource id each time, often the same bytes.
    The client wrote only the server's listed files to its disk cache, so the same made icon came over the network
    again for each body (and each session); the body was not drawn until then. Verb make-icon N makes a 400 KB icon
    from o01.dmi (fixed colour) on a new obj "made1" (scenes/mobswap, 50 ms lag, own empty cache folder). The first
    server: the client downloads it. A new server (the client stays, as at a round restart; new ids): the same icon
    must come from the disk cache.
    Also (first server) verb make-burst N: a new obj with a new look in a tick with 200 animate() calls; TGMC's new
    body (95). Each animate() was its own reliable message; Lidgren lets 64 wait for their ack, so the look (sent
    after them) came a round trip late, after the state that used it."""
    import shutil
    scene = mobswap_scene()
    folder = "RscCacheMadeicon"
    shutil.rmtree(Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "OpenDream" / folder, ignore_errors=True)
    p = Probe("odprobe", timeout=20)

    def drawn_after(command, name):
        t0 = time.time()
        p.command(command)
        while time.time() - t0 < 5:
            if any(s.get("name") == name for s in p.screen()["sprites"]):
                return round((time.time() - t0) * 1000)
            time.sleep(0.01)
        return None

    shown, burst = [], []
    # A client of its own with the cache folder from its start (the cache is cleaned at each connect); the second
    # scene reuses it
    SCENE_CVARS.extend(["--cvar", f"opendream.rsc_cache={folder}"])
    try:
        for server in (1, 2):
            odh("scene", "mobswap", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar,
                "--server-cvar", "net.fakelagmin=0.05", "--server-cvar", "opendream.preload_rate=0")
            p.wait_ready()
            if server == 1:
                burst = [drawn_after(f"make-burst {n}", f"burst{n}") for n in (1, 2, 3)]
            shown.append(drawn_after("make-icon 1", "made1"))
    finally:
        del SCENE_CVARS[-2:]
    print(f"  {case}: new look in a tick with 200 animate() calls drawn after (ms from the verb): {burst}")
    print(f"  {case}: made icon drawn after (ms from the verb): first server {shown[0]}, second server {shown[1:]}")
    if len(shown) < 2 or None in shown + burst:
        return [f"{case}: not drawn in 5 s: made {shown}, burst {burst}"]
    fails = []
    # The download is about 800 ms here; from the disk 330-410 ms (verb, state, the 400 KB file read and decoded)
    if shown[1] > 600:
        fails.append(f"{case}: the same made icon on a new server took {shown[1]} ms (first {shown[0]}): it came over "
                     f"the network again")
    if sorted(burst)[1] > BURST_MS:
        fails.append(f"{case}: a new look in a tick with 200 animate() calls was drawn after {burst} ms (want "
                     f"{BURST_MS}): it waited behind them")
    return fails


BURST_MS = 350  # median of 3: before 470-514 ms, after 241-263 ms (50 ms lag)


def run_netstorm(case, golden):
    """MISC-21, MISC-29: an explosion storm (scenes/netstorm, 30 a tick: each a new obj, a flick, an animate, for each
    client a sound and a camera shake) for a client 150 ms away (server net.fakelagmin). Each sound and each flick
    was a reliable message of its own: 1140 a second, and Lidgren lets 64 wait for their ack, so the server queued
    about 940 more each second (9170 after 10 s) and a new look came seconds late (7 s after 10 s, more than 40 s
    after the storm). Now a tick's flicks go in one FlickEventsBatch and its sounds and output() text in one MsgBatch.
    Also the client asked OpenAL for a source for each sound: past 256 each failed with an error and a stack trace
    in the log (8130 in that run); now the oldest auto channel sound gives up its source.
    Checks: messages waiting for the window (net.send_stats @queued) after 3 s of storm; a new look (verb mark) drawn
    after the storm; no OpenAL source errors in the client log."""
    stats = OUT / "scene_send_stats.txt"
    stats.unlink(missing_ok=True)
    client_log = OUT / "scene_od_client.log"
    p = Probe("odprobe", timeout=20)
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar,
        "--server-cvar", "net.fakelagmin=0.15", "--server-cvar", f"net.send_stats={stats}",
        "--server-cvar", "opendream.preload_rate=0")
    p.wait_ready()
    if p.send("sounds", "clear")["listener"].get("master_volume") != 0:
        return [f"{case}: the client is not silent (audio.mastervolume): not run"]
    log_from = client_log.stat().st_size

    def queued():
        try:
            for line in stats.read_text("utf-8").splitlines():
                if line.startswith("@queued\t"):
                    return int(line.split("\t")[1])
        except (OSError, ValueError):
            pass
        return 0

    # @queued is updated once a second, so only sample it when the file changes
    samples, stamp = [], [None]

    def sample():
        try:
            now = stats.stat().st_mtime_ns
        except OSError:
            return
        if now != stamp[0]:
            stamp[0] = now
            samples.append(queued())

    # Load boom.wav up front, or its download gets counted as queued storm messages
    boom = SCENES / case / "boom.wav"
    cached = (Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "OpenDream" / "RscCache" /
              hashlib.blake2b(boom.read_bytes(), digest_size=32).hexdigest().upper())
    p.command("beep 1")
    end = time.time() + 10
    while time.time() < end and not cached.exists():
        time.sleep(0.05)
    # The write before the storm can still include that download
    try:
        stamp[0] = stats.stat().st_mtime_ns
    except OSError:
        pass
    p.command("storm 30")
    t0 = time.time()
    while time.time() - t0 < 3:
        sample()
        time.sleep(0.05)
    storm_samples = len(samples)
    p.command("storm 0")
    t1 = time.time()
    p.command("mark")
    drawn = None
    # Wait for the new appearance, and for the queue to drain
    while time.time() - t1 < 10 and (drawn is None or time.time() - t1 < 1.5):
        sample()
        if drawn is None and any(s.get("name") == "mark1" for s in p.screen()["sprites"]):
            drawn = round((time.time() - t1) * 1000)
        time.sleep(0.05)
    most = max(samples, default=0)
    print(f"  {case}: @queued samples {samples[:storm_samples]} in the storm, {samples[storm_samples:]} after it")
    with open(client_log, "rb") as f:
        f.seek(log_from)
        al_errors = f.read().count(b"Too many simultaneous audio streams")
    print(f"  {case}: messages waiting for the window (most) {most}; new look after the storm drawn after {drawn} ms; "
          f"OpenAL source errors {al_errors}")

    # A sound whose file is still on the way, then a stop of its channel (verb voidtest; own empty disk cache, no
    # preload): it played when its file came, after the stop
    import shutil
    folder = "RscCacheNetstorm"
    shutil.rmtree(Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "OpenDream" / folder, ignore_errors=True)
    p.set_cvar("opendream.rsc_cache", folder)
    late = []
    try:
        p.send("sounds", "clear")
        p.command("voidtest")
        t2 = time.time()
        while time.time() - t2 < 5 and not any(s["kind"] in ("play", "void") for s in late):
            late += [s for s in p.send("sounds", "clear")["sounds"] if "late" in str(s.get("file"))]
            time.sleep(0.05)
    finally:
        p.set_cvar("opendream.rsc_cache", "RscCache")
    kinds = [s["kind"] for s in late]
    print(f"  {case}: a sound on channel 5 with its file on the way, then a stop of channel 5: {kinds}")

    fails = []
    if most > 100:
        fails.append(f"{case}: {most} messages waited for the reliable window: the link could not take the storm")
    if drawn is None or drawn > 2000:
        fails.append(f"{case}: a new look after the storm was drawn after {drawn} ms (want 2000 or less)")
    if al_errors:
        fails.append(f"{case}: {al_errors} sounds found no OpenAL source")
    if "play" in kinds or "void" not in kinds:
        fails.append(f"{case}: a sound stopped before its file came played after the stop ({kinds})")
    return fails


def run_stormdraw(case, golden):
    """PERF-10: draw work per map frame under many sprites (scenes/netstorm, verb still 300: 300 explosions in fixed
    places, each with a turned overlay, a third at alpha 150). Counts from the probe status over drawn frames
    (framewatch makes each frame drawn in full), not frame times. Each turned sprite made its own bilinear copy of its
    frame in a render target each frame: 300 copies and 300 render target rents a frame; now one shared copy per
    frame texture."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "netstorm", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    p.command("storm 0")

    def wait_turned(want):
        deadline, n = time.time() + 5, -1
        while time.time() < deadline:
            n = sum(1 for s in p.screen()["sprites"]
                    if abs(s["transform"][0] - 1) > 1e-3 or abs(s["transform"][1]) > 1e-3)
            if n == want:
                break
            time.sleep(0.05)
        return n

    p.command("still 300")
    p.command("pulse 100")
    turned = wait_turned(300)
    a = p.send("status")
    p.framewatch(10)
    b = p.send("status")
    frames = max(1, b["frames_rendered"] - a["frames_rendered"])
    per = {k: (b[k] - a[k]) / frames for k in ("sprites_drawn", "smooth_passes", "rt_rents", "full_renders", "animated_looks", "animated_copies", "float_order_lists")}
    print(f"  {case}: turned sprites {turned}; per drawn frame ({frames}): " +
          ", ".join(f"{k} {v:.1f}" for k, v in per.items()))
    fails = []
    if turned < 300:
        fails.append(f"{case}: {turned} turned explosion sprites drawn, want 300")
    if per["sprites_drawn"] < 600:
        fails.append(f"{case}: {per['sprites_drawn']:.0f} sprites a frame, want 600 or more")
    # Margins: the shared copies are made once; a few may come back after a cache drop
    if per["smooth_passes"] > 5:
        fails.append(f"{case}: {per['smooth_passes']:.0f} bilinear copies a frame, want 5 or less (one per frame texture)")
    if per["rt_rents"] > 20:
        fails.append(f"{case}: {per['rt_rents']:.0f} render target rents a frame, want 20 or less")
    if per["animated_looks"] > 150:
        fails.append(f"{case}: {per['animated_looks']:.0f} animated looks made a frame for 100 animated atoms, want one each")
    # A new full copy of the base look only when the base changes, not each frame. All 100 pulses end a step in the
    # same frame once a second: up to 100 copies in the 10-12 frames counted.
    if per["animated_copies"] > 40:
        fails.append(f"{case}: {per['animated_copies']:.0f} full copies of a look a frame for 100 animated atoms, want 40 or less")
    # No overlay here is on a float layer: their order needs no new list
    if per["float_order_lists"] > 10:
        fails.append(f"{case}: {per['float_order_lists']:.0f} overlay order lists made a frame, want 10 or less")

    # The same 300 again after all went: the resource update callbacks must not grow. The overlay icons of an atom
    # stayed in their file's callback list when the atom went or its look changed; each remove scanned that list, and
    # in a long storm the client spent all its time there.
    p.command("still 0")
    wait_turned(0)
    p.command("still 300")
    p.command("pulse 100")
    wait_turned(300)
    c = p.send("status")
    grown = c["resource_callbacks"] - b["resource_callbacks"]
    print(f"  {case}: resource callbacks {b['resource_callbacks']} -> {c['resource_callbacks']} after the 300 were made again")
    if grown > 30:
        fails.append(f"{case}: resource update callbacks grew by {grown} when 300 atoms were made again (icons kept after they went)")
    p.command("still 0")
    return fails


def run_busycrowd(case, golden):
    """TG-17: frame work with a crowd of /tg/-like humans on fire and bonfires (scenes/busycrowd -D AUTO: 60 humans with 15 items each,
    KEEP_TOGETHER, 24 float-layer overlays each, fire overlay and light underlay changed every 0.2 s; 6 bonfire
    particle emitters). Counts per drawn frame from the probe status (framewatch: each frame drawn in full), not frame
    times. Garbage made each frame took the GC to about half of the main thread in /tg/ engineering with 120 humans:
    the float-layer order lists of each human, its keep-together member lists, and the hold-check keys of all sprites
    in frames that particles keep from being held."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "busycrowd", 500, 500, "--od-only", "--wait", 0, "-D", "AUTO", "--cvar", p.cvar)
    p.wait_ready()
    deadline, lights, humans, chats = time.time() + 10, 0, 0, 0
    while time.time() < deadline:
        sprites = p.screen()["sprites"]
        states = [s.get("icon_state") for s in sprites if not s.get("maptext")]
        lights, humans = states.count("light"), states.count(None)
        chats = sum(1 for s in sprites if s.get("maptext"))
        if lights >= 60 and humans >= 61 and chats >= 20:
            break
        time.sleep(0.1)
    a = p.send("status")
    p.framewatch(10)
    b = p.send("status")
    frames = max(1, b["frames_rendered"] - a["frames_rendered"])
    keys = ("float_order_lists", "kt_lists", "hold_keys", "visibility_bounds", "icon_updates", "overlay_icons_made",
            "kt_draws", "maptext_draws")
    per = {k: (b.get(k, 0) - a.get(k, 0)) / frames for k in keys}
    print(f"  {case}: {humans - 1} humans, {lights} lights, {chats} chat texts; per drawn frame ({frames}): " +
          ", ".join(f"{k} {v:.1f}" for k, v in per.items()))
    fails = []
    if lights < 60 or humans < 61 or chats < 20:
        fails.append(f"{case}: {humans - 1} humans, {lights} lights and {chats} chat texts drawn, want 60, 60, 20")
    # A group's texture is drawn again only when what is in it changes; the fire and light (KEEP_APART) change the
    # human's look 10 times a second but not its group (old: each group each frame, 60)
    if per["kt_draws"] > 10:
        fails.append(f"{case}: {per['kt_draws']:.0f} keep-together textures drawn a frame, want 10 or less")
    # A chat text is laid out when it is new (old: each text each frame, 20 or more)
    if per["maptext_draws"] > 3:
        fails.append(f"{case}: {per['maptext_draws']:.0f} maptext texts laid out a frame, want 3 or less")
    # Old: 1 a human a frame (its overlays; the one underlay needs none)
    if per["float_order_lists"] > 5:
        fails.append(f"{case}: {per['float_order_lists']:.0f} float-layer order lists made a frame, want 5 or less")
    # Old: 2 a human a frame (members, and the sorted copy for drawing)
    if per["kt_lists"] > 5:
        fails.append(f"{case}: {per['kt_lists']:.0f} keep-together member lists made a frame, want 5 or less")
    # Particles on screen: no frame can be held, so no sprite keys (old: one a sprite, about 2000)
    if per["hold_keys"] > 50:
        fails.append(f"{case}: {per['hold_keys']:.0f} hold-check keys a frame with particles on screen, want 50 or less")
    # Bounds only for entities on the map (61 mobs, 6 bonfires), not for the 900 items in the humans' contents
    if per["visibility_bounds"] > 200:
        fails.append(f"{case}: bounds of {per['visibility_bounds']:.0f} entities worked out a frame, want 200 or less "
                     "(items in contents are never drawn)")
    # A new overlay in each group, then a new icon in each eyelid render target that each group shows: every group
    # texture is drawn again (the kept texture is not shown)
    for verb, what in (("dress", "an overlay was added to"), ("eyes", "the eyelid target changed in")):
        a = p.send("status")
        p.command(verb)
        deadline, drawn = time.time() + 3, 0
        while time.time() < deadline and drawn < 60:
            time.sleep(0.1)
            drawn = p.send("status")["kt_draws"] - a["kt_draws"]
        if drawn < 60:
            fails.append(f"{case}: {drawn} keep-together textures drawn after {what} each of 60 groups")
    return fails


def run_rejoin(case, golden):
    """MISC-24: a client that leaves and joins the same server again (a lost connection, .reconnect) gets its old
    mob back by key (client/New sets only mob). client.eye stayed null: the client was attached to no entity and drew
    nothing. scenes/netstorm (no storm): the client leaves and joins again; it must draw what it drew before.
    MISC-32: "Reconnect" (the OpenDream menu, MISC-48; was the title bar menu) while connected, and .reconnect after the
    connection is gone (OD did nothing then: no server to go back to). MISC-16: an alert() of the old session
    must close."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "netstorm", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar,
        "--cvar", f"opendream.test_prompt_dir={slot_name('odprompt')}")
    p.wait_ready()

    def drawn():
        return sorted(str(s.get("name")) for s in p.screen()["sprites"])

    def connects():
        return p.send("status").get("connects", 0)

    def back_in(label, since, secs=10):
        after, t0 = [], time.time()
        while time.time() - t0 < secs:
            try:
                st = p.send("status")
                if st.get("runlevel") == "InGame" and st.get("connects", 0) > since:
                    after = drawn()
                    if after == before:
                        break
            except ProbeError:
                pass
            time.sleep(0.1)
        took = round(time.time() - t0, 1)
        print(f"  {case}: {label}: before {len(before)} sprites, after {len(after)} ({took} s)")
        if after != before:
            fails.append(f"{case}: {label}: the client drew {len(after)} sprites, before {len(before)}")

    fails = []
    before = drawn()
    p.send("disconnect")
    deadline = time.time() + 15
    while True:
        try:
            p.send("connect", scene_state().get("scene_od_port"))
            break
        except ProbeError:
            if time.time() > deadline:
                raise
            time.sleep(0.1)
    back_in("probe connect", -1)

    # Title bar "Reconnect" while connected, with an alert() of this session open
    p.command("ask")
    end = time.time() + 5
    while time.time() < end and not any(q.get("title") == "R1" for q in prompts_now()):
        time.sleep(0.1)
    if not any(q.get("title") == "R1" for q in prompts_now()):
        fails.append(f"{case}: the scene's alert did not open")
    # MISC-48: no menu bar in this skin: Reconnect is in the OpenDream submenu of the title bar menu
    items = p.send("sysmenu")["items"]
    if "  Reconnect" not in items:
        fails.append(f"{case}: no Reconnect in the title bar menu's OpenDream submenu: {items}")
    n = connects()
    p.send("sysmenu_select", "Reconnect")
    back_in("title bar OpenDream > Reconnect", n)
    if any(q.get("title") == "R1" for q in prompts_now()):
        fails.append(f"{case}: the old session's alert stays open after the reconnect")

    # Connection gone (the client sits on the connect screen): .reconnect joins the last server
    n = connects()
    p.send("disconnect")
    end = time.time() + 5
    while time.time() < end and p.send("status").get("runlevel") != "Initialize":
        time.sleep(0.05)
    p.command(".reconnect")
    back_in(".reconnect with no connection", n)

    # MISC-6: a lost connection the server has not seen yet (a killed client, a dropped link): the client's leave
    # goes nowhere (net.fakeloss 1), then it joins again from the same address. The engine named it name_2, a new
    # user: a second mob, and the old one came back only after the 25 s timeout. Now the new join takes the name
    # and the old connection is dropped (BYOND gives the key to the new connection).
    n = connects()
    p.set_cvar("net.fakeloss", 1)
    try:
        p.send("disconnect")
        end = time.time() + 5
        while time.time() < end and p.send("status").get("runlevel") != "Initialize":
            time.sleep(0.05)
    finally:
        p.set_cvar("net.fakeloss", 0)
    p.send("connect", scene_state().get("scene_od_port"))
    back_in("join again before the server saw the leave", n)
    return fails


def run_coldglide(case, golden):
    """A change of body while its icon files are still on the way (scenes/mobswap, its own empty disk cache, 50 ms
    lag, no preload; TGMC: an admin's ctrl-shift click spawn soon after join). The body is not drawn until its files
    come (opendream.icon_wait), but it walks at once: the view must glide with it. OD glided only an atom with a
    drawn look, so the view jumped a tile at each step (TGMC tour step spatial_agent, cold). The new HUD's icon file
    is also on the way: OD took the old HUD off at once and drew no HUD for some frames (TGMC: about 50 ms). The old
    HUD is deleted in the swap tick (TGMC's spatial agent deletes the ghost): it must stay drawn until the switch."""
    import shutil, threading
    scene = mobswap_scene()
    folder = "RscCacheColdglide"
    shutil.rmtree(Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / "OpenDream" / folder, ignore_errors=True)
    (scene / "go.txt").unlink(missing_ok=True)
    p = Probe("odprobe", timeout=20)
    odh("scene", "mobswap", 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar,
        *sum((["--server-cvar", c] for c in (*LAG, "opendream.preload_rate=0")), []))
    p.wait_ready()
    p.set_cvar("opendream.rsc_cache", folder)
    try:
        watch = {}
        t = threading.Thread(target=lambda: watch.update(p.framewatch(300)))
        t.start()
        time.sleep(0.2)
        (scene / "go.txt").write_text("1", "utf-8")
        t.join()
    finally:
        p.set_cvar("opendream.rsc_cache", "RscCache")
    rows = []
    for line in watch.get("detail") or []:
        m = re.match(r"(\d+) eye (\d+) at ([\d.-]+),([\d.-]+) self (\d+)/(\d+) screen (\d+)/(\d+)", line)
        if m:
            rows.append((int(m[1]), int(m[2]), float(m[3]), int(m[5]), int(m[7])))
    swap = next((i for i, r in enumerate(rows) if rows and r[1] != rows[0][1]), None)
    if swap is None:
        return [f"{case}: the view did not go to the body"]
    after = rows[swap:]
    xs = [r[2] for r in after]
    end = next((i for i, x in enumerate(xs) if x >= 5.0), len(xs))
    gliding = [x for x in xs[:end] if 4.0 < x < 5.0]
    hidden = sum(1 for r in after[:end] if r[3] == 0)
    print(f"  {case}: first step: {len(gliding)} frames on the way, {hidden} of them with the body not drawn yet")
    fails = []
    # The new HUD's icon is in a file of the body: the old HUD must stay until the new one can be drawn
    empty = [(r[0] - rows[0][0], r[4]) for r in rows if r[4] < 450]
    print(f"  {case}: frames with less than the 450 HUD objects drawn: {len(empty)} of {len(rows)}")
    if empty:
        fails.append(f"{case}: {len(empty)} frames showed the HUD in part or not at all (ms, drawn): {empty[:8]}")
    if hidden == 0:
        fails.append(f"{case}: the body's files were there at the swap (not cold): the case checks nothing")
    if len(gliding) < 3:
        fails.append(f"{case}: the view did not glide on the first step while the body waited for its files: x went {xs[:30]}")
    return fails


def run_screendel(case, golden):
    """Screen objects deleted with no change of client.screen (scenes/mobswap: 50 of the 452 HUD objects, del.txt).
    BYOND takes a deleted object out of client.screen (parity screendel): it goes off the screen in that tick. The OD
    server kept it in client.screen (len the same) and told the client nothing, so the client drew it 0.1 s more
    (a deleted screen object's sprite was kept for a screen change that did not come)."""
    import threading
    scene = mobswap_scene()
    for f in ("go.txt", "del.txt"):
        (scene / f).unlink(missing_ok=True)
    p = Probe("odprobe", timeout=20)
    odh("scene", "mobswap", 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    p.wait_ready()
    watch = {}
    t = threading.Thread(target=lambda: watch.update(p.framewatch(120)))
    t.start()
    time.sleep(0.2)
    (scene / "del.txt").write_text("1", "utf-8")
    t.join()
    rows = []
    for line in watch.get("detail") or []:
        m = re.match(r"(\d+) eye (\d+) .* screen (\d+)/(\d+) .* objs (\d+)", line)
        if m:
            rows.append((int(m[1]), int(m[2]), int(m[3]), int(m[5])))
    if not rows:
        return [f"{case}: no frames watched"]
    tick = next((i for i, r in enumerate(rows) if r[1] != rows[0][1]), None)
    if tick is None:
        return [f"{case}: the eye did not move in {rows[-1][0] - rows[0][0]} ms"]
    events = (scene / "events_od.txt").read_text("utf-8") if (scene / "events_od.txt").exists() else ""
    m = re.search(r"del (\d+)", events)
    server_len = int(m[1]) if m else None
    base_drawn, base_objs = rows[0][2], rows[0][3]
    late = [(r[0] - rows[tick][0], r[2]) for r in rows[tick:] if r[2] > base_drawn - 50]
    end_objs = rows[-1][3]
    print(f"  {case}: before {base_drawn} drawn, {base_objs} in client.screen; server client.screen.len after del "
          f"{server_len}; client.screen at the end {end_objs}; frames with deleted objects still drawn {len(late)}")
    fails = []
    if server_len != base_objs - 50:
        fails.append(f"{case}: client.screen.len on the server after del() of 50 is {server_len}, want {base_objs - 50}")
    if end_objs != base_objs - 50:
        fails.append(f"{case}: the client's screen has {end_objs} objects at the end, want {base_objs - 50}")
    if late:
        fails.append(f"{case}: deleted screen objects drawn after their tick (ms, drawn): {late[:8]}")
    return fails


def run_mapfont(case, golden):
    """HUD maptext in a font of the game (scenes/mapfont): the first frame that shows the text must be the same as the
    frames after it. OD fetched a font when a maptext first used it and drew the text in the default face until it
    came (TGMC's observer buttons on the first aghost: "28:5" over "1", big, for a tick). The font has a new name
    each run, so a reused client has not seen it."""
    import shutil, threading
    from PIL import Image, ImageChops
    scene = HERE.parent / "scenes" / "mapfont"
    name = f"F{int(time.time() * 1000) % 10**9}"
    fonts = scene / "fonts"
    shutil.rmtree(fonts, ignore_errors=True)
    fonts.mkdir()
    shutil.copy(OD_ROOT / "Resources" / "Fonts" / "NotoSans-Italic.ttf", fonts / f"{name}.ttf")
    (scene / "font.dm").write_text(f'#define FONT_NAME "{name}"\n#define FONT_FILE \'fonts/{name}.ttf\'\n', "utf-8")
    (scene / "go.txt").unlink(missing_ok=True)
    p = Probe("odprobe", timeout=20)
    odh("scene", "mapfont", 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    p.wait_ready()
    time.sleep(0.5)
    dump = {}
    t = threading.Thread(target=lambda: dump.update(p.framedump(240, 20)))
    t.start()
    time.sleep(0.3)
    (scene / "go.txt").write_text("1", "utf-8")
    t.join()
    frames = sorted((p.dir / "framedump").glob("*.png"))
    looks = []  # distinct looks in order, each with its first frame
    for f in frames:
        im = Image.open(f).convert("RGB")
        if not looks or ImageChops.difference(im, looks[-1][1]).getbbox():
            looks.append((f.name, im))
    print(f"  {case}: {len(frames)} kept frames, looks {[n for n, _ in looks]}")
    if len(looks) < 2:
        return [f"{case}: the text did not show in {dump.get('ms', 0):.0f} ms"]
    if len(looks) > 2:
        return [f"{case}: the text showed in {len(looks) - 1} looks, want 1 (first {looks[1][0]}, then {looks[2][0]}): "
                f"see {p.dir / 'framedump'}"]
    return []


def run_jitter(case, golden):
    """A short animated move (scenes/jitter: TGMC's do_jitter_animation with set moves, down to 1 px). Each arrow must
    move in each 3 s cycle. OD cut the animated offset to a whole pixel toward zero, so a 1 px move never showed
    (the jitter rolls one a third of the time: case "animations" failed now and then)."""
    p = Probe("odprobe")
    odh("scene", case, 700, 700, "--od-only", "--wait", 1, "--cvar", p.cvar)
    cycles = 2
    looks = {}
    try:
        p.wait_ready()
        t0 = time.time()
        while time.time() - t0 < cycles * 3:
            c = int((time.time() - t0) // 3)
            for x in p.screen()["sprites"]:
                if x.get("icon_state") == "arrow" and x.get("name"):
                    looks.setdefault(x["name"], [set() for _ in range(cycles)])[c].add((round(x["x"]), round(x["y"])))
            time.sleep(0.02)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    if len(looks) != 7:
        return [f"{case}: {len(looks)} arrows seen, want 7"]
    still = sorted(name for name, per in looks.items() if any(len(s) < 2 for s in per))
    return [f"{case}: no move seen for {', '.join(still)}"] if still else []


def animloop_start(rows):
    """A start: the first frame where a dot of 1-5 leaves 0 after all of them were at 0 for 0.8 s"""
    since = None
    for j, (t, ys) in enumerate(rows):
        if all(y == 0 for y in ys[:5]):
            since = t if since is None else since
        else:
            if since is not None and t - since >= 800 and j > 0 and rows[0][0] < since:
                return j
            since = None
    return None


def run_animloop(case, golden):
    """animate(loop) (scenes/animloop; BYOND counts filmed by the main session): a two-step move plays N passes for
    loop = N, one for no loop and loop = 0; a one-step move shows one pass. OD played one pass more for N >= 1.
    After animate(D) (stop) and pixel_y = 0, BYOND shows the dot at 0 at once; OD kept the old animated place."""
    p = Probe("odprobe")
    odh("scene", case, 700, 700, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        p.wait_ready()
        # A cycle is 5 s: a 1 s rest, the passes (up to 1.8 s), then nothing. From any start, 10 s hold a whole rest
        # and the 2.6 s after it (the worst case starts just inside a rest: 1 + 5 + 1 + 2.6).
        rows = track(p, "dot", 10000)
        names = ["no loop", "loop=0", "loop=1", "loop=2", "loop=3", "loop=-1", "1 step loop=3"]
        if not rows or len(rows[0][1]) != len(names):
            return [f"{case}: probe saw {len(rows[0][1]) if rows else 0} dots, want {len(names)}"]
        j0 = animloop_start(rows)
        if j0 is None or rows[-1][0] - rows[j0][0] < 2600:
            # The cycle runs on the server's sleep(): a loaded machine stretches it past 10 s (HARNESS-5)
            print(f"  {case}: no rest and whole cycle in 10 s: tracked 10 s more once (machine load?)")
            rows = track(p, "dot", 10000)
            j0 = animloop_start(rows) if rows and len(rows[0][1]) == len(names) else None
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    if j0 is None or rows[-1][0] - rows[j0][0] < 2600:
        return [f"{case}: no rest and whole cycle in 10 s (twice)"]
    fails = []
    t_start = rows[j0][0]
    # animate(D) and pixel_y = 0 1 s before the start: the loop=-1 dot (still moving) and the one-step dot (at the
    # top) must rest at 0 from then on
    for k in (5, 6):
        late = [round(t - t_start) for t, ys in rows[:j0] if -900 <= t - t_start < -50 and ys[k] != 0]
        if late:
            fails.append(f"{case}: {names[k]} dot not at 0 after animate(D) and pixel_y = 0 ({late[0]} ms before the "
                         f"start), BYOND at once")
    want = [1, 1, 1, 2, 3, None, 1]
    cycle = [r for r in rows[j0:] if r[0] - t_start < 3900]  # before the next rest
    for k, name in enumerate(names):
        if want[k] is None:
            continue
        passes, up = 0, False
        for t, ys in cycle:
            # 70 and 30, not 90 and 10: with few frames a second (a loaded machine) a peak can fall between frames
            if ys[k] >= 70 and not up:
                passes, up = passes + 1, True
            elif ys[k] <= 30:
                up = False
        if passes != want[k]:
            fails.append(f"{case}: {name}: {passes} passes, BYOND {want[k]}")
    return fails


def run_bigdoor(case, golden):
    """TGMC multi-tile doors (scenes/bigdoor): 64 px icon, bound_width/bound_height 64 set in New(). BYOND (screenshot):
    the sprite covers both tiles, and the second turf lists the door in its contents (parity suite bigatom), so a
    click on the second tile hits the door. Also the scene sets maxx/maxy but no maxz: OD made no z-level, so the
    mob was in nullspace and the view was black."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        s = p.wait_ready(timeout=20)
    except ProbeError as e:
        return [f"{case}: probe: {e} (no frame: is the mob on the map?)"]
    log = server_log().read_text("utf-8", "replace")
    want_log = 'contents 3,5: ["hdoor"] 6,3: ["vdoor"]'
    if want_log not in log:
        fails.append(f"{case}: server log has no '{want_log}'")
    w, h = s["width"], s["height"]
    tile = w / 7
    sprites = {x["name"]: x for x in s["sprites"] if x["name"] in ("hdoor", "vdoor")}
    for name, size in (("hdoor", (2, 1)), ("vdoor", (1, 2))):
        sp = sprites.get(name)
        if not sp:
            fails.append(f"{case}: {name} not drawn")
        elif (round(sp["w"] / tile, 1), round(sp["h"] / tile, 1)) != size:
            fails.append(f"{case}: {name} drawn {sp['w']}x{sp['h']} px, want {size} tiles of {tile} px")

    def at(x, y):  # tile centre, view 3 around 4,4
        return (x - 0.5) * tile, (7.5 - y) * h / 7

    for (x, y), want in (((2, 5), "hdoor"), ((3, 5), "hdoor"), ((4, 5), "turf"), ((6, 2), "vdoor"), ((6, 3), "vdoor"),
                         ((6, 4), "turf")):
        got = p.pick(*at(x, y)).get("name")
        if got != want:
            fails.append(f"{case}: click on {x},{y} hits {got}, want {want}")
    return fails


def run_paintstall(case, golden):
    """A shown popup (scenes/paintstall) takes 30 new sizes, 0.3 s apart, its page the same. Each size must get a
    page frame at that size within 250 ms. The web view asked CEF for a copy of the old frame on each resize; about
    1 resize in 5 then got no frame at its size until the page changed (TGMC: a TGUI prompt showed after the 1 s
    wait with the last prompt's frame stretched, for about 4 s)."""
    p = Probe("odprobe")
    odh("scene", case, 700, 500, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def pop():
        return next((x for x in p.popups() if x["name"] == "tgstall"), {})

    try:
        p.wait_ready()
        end = time.time() + 10
        while time.time() < end and not pop().get("shows"):
            time.sleep(0.05)
        p.command("resizes 30")
        end, res = time.time() + 15, {}
        while time.time() < end:
            res = pop()
            if res.get("sizes", "").count(",") >= 30:
                break
            time.sleep(0.1)
        time.sleep(0.4)
        res = pop()
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    fails = []
    if res.get("sizes", "").count(",") < 30:
        fails.append(f"{case}: drawn sizes {res.get('sizes')!r}, want 31 sizes")
    if res.get("paint_stalls") or res.get("show_timeouts"):
        fails.append(f"{case}: {res.get('paint_stalls')} sizes with no page frame at that size in 250 ms (longest wait"
                     f" {res.get('paint_lag_max')} ms), {res.get('show_timeouts')} shows timed out")
    return fails


def uifocus_return(case, p):
    """MISC-33: Return gives the page a keypress with key code 13 (Windows' WM_CHAR) and a new line in a textarea.
    OD sent CEF a Char event with code 8 (backspace): no keypress for Enter, no new line."""
    fails = []
    codes = p.js_eval("vv", "window.kp.join()")
    if "13" not in codes.split(","):
        fails.append(f"{case}: vv: keypress codes for 'abc' and Enter {codes}, want 13 for Enter")
    p.send("js", "vv", "document.getElementById('ta').focus()")
    for _ in range(40):
        if p.js_eval("vv", "document.activeElement.id") == "ta":
            break
        time.sleep(0.05)
    p.keys("a{ENTER}b")
    got = ""
    for _ in range(40):
        got = p.js_eval("vv", "JSON.stringify(document.getElementById('ta').value)")
        if got == '"a\\nb"':
            break
        time.sleep(0.05)
    if got != '"a\\nb"':
        fails.append(f"{case}: vv: a, Enter, b in a textarea gave {got}, want \"a\\nb\"")
    return fails


def uifocus_select(case, p, wait_event):
    """VV's "Select option" menu: a click opens the list, which must be drawn, and a click on an item picks it. CEF
    paints an open <select> list as a popup widget in a buffer of its own; OD drew only the view, so the list never
    showed (a blind click still picked)."""
    from PIL import Image
    dump = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / slot_name("odprobe") / "framedump"

    def light_px():
        p.framedump(3, 3)
        newest = max(dump.glob("*.png"), key=lambda f: f.stat().st_mtime)
        return Image.open(newest).convert("L").point(lambda v: 255 if v > 235 else 0).histogram()[255]

    closed = light_px()
    p.send("mouseat", "vv", 30, 10, "left")  # the <select> at 8,8 100x19
    opened = 0
    for _ in range(20):
        if (opened := light_px()) > closed + 5000:
            break
        time.sleep(0.05)
    fails = []
    if opened <= closed + 5000:
        fails.append(f"{case}: vv: the open <select> list is not drawn ({closed} light px closed, {opened} open)")
    p.send("mouseat", "vv", 30, 87, "left")  # "Two", the third row of the list under the menu
    if (got := wait_event("pick two")) is not None:
        fails.append(f"{case}: vv: a click on 'Two' in the open list: events {got!r}, want 'pick two'")
    # MISC-3: Esc does not close a browse() popup (BYOND: no skin or page code closes VV on Esc; only TGUI pages
    # close themselves). In the page, and as an OS key with the map focused.
    p.keys("{ESC}")
    p.command(".winset map.focus=true")
    p.send("keycombo", "Escape")
    if "vv" not in [x["name"] for x in p.popups()]:
        fails.append(f"{case}: vv: Esc closed the popup (MISC-3: BYOND keeps it)")
    return fails


def run_uifocus(case, golden):
    """T24 (TGMC: windows that open do not take the keys, e.g. View Variables and tgui_input_text). scenes/uifocus.
    A page that focuses its text box itself (VV on load, TGUI from a timer) must get the typed text at once, and after
    the TGUI input closes (winset map focus) the keys move the mob. OD gave the web view the keyboard, but the OS
    text input was started only when CEF asked for a virtual keyboard, which it does for a click in a text box, not
    for focus() from script: so arrows and Enter worked, typed letters went nowhere until the user clicked the box."""
    events = HERE.parent / "scenes" / case / "events_od.txt"
    events.unlink(missing_ok=True)
    p = Probe("odprobe")
    odh("scene", case, 500, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def wait_event(want, secs=4):
        end = time.time() + secs
        text = ""
        while time.time() < end:
            text = events.read_text("utf-8", "replace") if events.exists() else ""
            if want in text:
                return None
            time.sleep(0.05)
        return text.strip().replace("\n", " | ")

    def wait_focus(want, secs=4):
        end, got = time.time() + secs, {}
        while time.time() < end:
            got = p.focus()
            if got.get("focus") == want and (want is None or got.get("text_input")):
                return None
            time.sleep(0.05)
        return got

    fails = []
    try:
        p.wait_ready()
        for verb, ctl, typed, want in (("vv", "vv.browser", "abc", "vvtext abc"), ("tgin", "tgin.browser", "xyz", "tgtext xyz")):
            p.command(verb)
            if (got := wait_focus(ctl)) is not None:
                fails.append(f"{case}: {verb}: focus {got}, want {ctl} with OS text input on")
                continue
            # The page's own focus() must have reached the box before the keys (TGUI's is from a timer)
            for _ in range(40):
                if p.js_eval(ctl.split(".")[0], "document.activeElement.tagName") in ("INPUT", "TEXTAREA"):
                    break
                time.sleep(0.05)
            p.keys(typed + "{ENTER}")
            if (got := wait_event(want)) is not None:
                fails.append(f"{case}: {verb}: typed '{typed}' and Enter, events {got!r}, want '{want}'")
            if verb == "vv":
                fails += uifocus_return(case, p)
                fails += uifocus_select(case, p, wait_event)
        # The TGUI input closed and gave focus to the map: the arrow keys move the mob
        if (got := wait_focus(None)) is not None:
            fails.append(f"{case}: after the TGUI input closed: focus {got}, want none (the map)")
        p.keys("{UP}")
        if (got := wait_event("moved north")) is not None:
            fails.append(f"{case}: Up after the TGUI input closed did not move the mob (events {got!r})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_tguifirst(case, golden):
    """A popup that shows itself as TGUI does (scenes/tguifirst): hidden, is-visible, then size and pos after a winget.
    Each drawn frame must show a page frame of the popup's size, and the popup must show at its final size. The first
    open showed a white 400x400 box, then the page frame of another size, for about 300 ms."""
    p = Probe("odprobe")
    odh("scene", case, 700, 500, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def wait_pop(sizes_end, secs=6):
        end, pop = time.time() + secs, {}
        while time.time() < end:
            pop = next((x for x in p.popups() if x["name"] == "tgtest"), {})
            if pop.get("sizes", "").endswith(sizes_end) and pop.get("drawn", 0) > 5:
                break
            time.sleep(0.05)
        return pop

    try:
        p.wait_ready()
        first = wait_pop("325x330")
        # G7 (/tg/: TGUI inputs had no focus when opened): a shown popup's page takes the keys, as BYOND
        focus = None
        for _ in range(20):
            if (focus := p.focus().get("focus")) == "tgtest.browser":
                break
            time.sleep(0.1)
        # NSV-5: the page's cef_to_byond("byond://?cefcheck=1") reaches /client/Topic, which calls cefok() back
        cef_title = None
        end = time.time() + 3
        while cef_title != "cef_to_byond ok" and time.time() < end:
            cef_title = p.js_eval("tgtest.browser", "document.title")
            if cef_title != "cef_to_byond ok":
                time.sleep(0.1)
        p.command("reopen")
        time.sleep(0.3)
        second = wait_pop("400x120")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    fails = []
    if cef_title != "cef_to_byond ok":
        fails.append(f"{case}: page title {cef_title!r}, want 'cef_to_byond ok' (old tgui sends with cef_to_byond: "
                     "NSV13's chat panel never said ready, the game kicked the player after 2 minutes)")
    if focus != "tgtest.browser":
        fails.append(f"{case}: keyboard focus {focus!r} after the popup was shown, want 'tgtest.browser' (its page)")
    if first.get("first_frame") != "325x330/325x330":
        fails.append(f"{case}: first drawn frame (popup/page) {first.get('first_frame')!r}, want '325x330/325x330'")
    if second.get("sizes") != "|325x330|400x120":
        fails.append(f"{case}: drawn popup sizes {second.get('sizes')!r}, want '|325x330|400x120' (shown at its size)")
    if second.get("stale"):
        fails.append(f"{case}: {second['stale']} of {second['drawn']} frames drew a page frame of another size")
    return fails


def white_share(png, pop):
    """Share of near-white pixels in a popup's rect in a frame dump png"""
    import numpy as np
    from PIL import Image
    a = np.asarray(Image.open(png).convert("RGB"))
    x, y, w, h = pop["x"], pop["y"], pop["w"], pop["h"]
    box = a[max(0, y):y + h, max(0, x):x + w]
    return float((box.min(axis=2) > 235).mean()) if box.size else 0.0


def run_tguiwhite(case, golden):
    """TG-48 (/tg/: TGUI windows white until the mouse moves over them). scenes/tguiwhite opens one pooled window
    again and again at another size, as tgui does: new content, hidden, then size, pos and is-visible in one go. Link:
    80 ms latency. No drawn frame may have white in the window, with no mouse event. CEF can give the first frame at
    a new size with a dirty rect of a part of it (400x120 with 0,0 325x120); the web view's new image got only that
    part, the rest stayed clear and the white panel showed (here a 75 px strip; a caret blink as the dirty rect: all
    white). It stayed until the page drew there again (a hover). Not every run hits it on the old build (CEF's timing:
    2 runs in 14 here, 3 opens in 40 on /tg/); Content.Tests WebViewFrameTests is the sure test."""
    p = Probe("odprobe")
    odh("scene", case, 700, 560, "--od-only", "--wait", 0, "--cvar", p.cvar, "--server-cvar", "net.fakelagmin=0.08")

    def pop():
        return next((x for x in p.popups() if x["name"] == "tgw"), {})

    def wait(cond, secs=5):
        end, got = time.time() + secs, {}
        while time.time() < end:
            if cond(got := pop()):
                return got
            time.sleep(0.02)
        return None

    opens = 24
    try:
        p.wait_ready()
        if not (first := wait(lambda x: x.get("visible"), 10)):
            return [f"{case}: the window did not show"]
        shows = first.get("shows", 0)
        area = {"x": first["x"], "y": first["y"], "w": 400, "h": 331}
        # The verb opens the window 24 times, 0.5 s apart: 400x120 (/tg/'s alert) after 325x331 (its list input)
        # and back; is-visible 0-30 ms after the size (winsets of one batch can come in two frames). Every frame
        # is looked at, in dumps of 120 frames until the last show (the frame rate is the display's).
        white, frames, command, end = [], 0, f"cycles {opens}", time.time() + 30
        while time.time() < end:
            dump = p.framedump(120, 120, command=command) if command else p.framedump(120, 120)
            command = None
            frames += dump.get("frames", 0)
            for f in sorted((p.dir / "framedump").glob("*.png")):
                if (s := white_share(f, area)) * 400 * 331 > 1500:
                    white.append((f"{frames}:{f.stem}", round(s * 400 * 331)))
            if (done := pop()).get("shows", 0) - shows >= opens:
                break
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: {done.get('shows', 0) - shows} shows, {frames} frames, {len(white)} with white in the window: {white[:6]}")
    fails = []
    if done.get("shows", 0) - shows < opens:
        fails.append(f"{case}: {done.get('shows', 0) - shows} shows, want {opens}")
    if white:
        fails.append(f"{case}: {len(white)} drawn frames had white in the window (frame, white px): {white[:6]}")
    return fails


def run_earlynav(case, golden):
    """T32: a page that calls the game with location.href = "byond://..." while it loads, as TGUI's Byond.call does
    (scenes/earlynav: is-visible from its head). OD cancelled the navigation, but Chromium had stopped loading the
    page: no body, no load event, no paint; the popup showed white after its 1 s show wait and stayed white. The page
    must load (its title, set at its load event) and the popup must be drawn only with a page frame."""
    p = Probe("odprobe")
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    pop = {}
    try:
        p.wait_ready()
        end = time.time() + 6
        while time.time() < end:
            pop = next((x for x in p.popups() if x["name"] == "tgslow"), {})
            if pop.get("drawn", 0) > 20 and pop.get("title") == "earlynav loaded":
                break
            time.sleep(0.05)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: title {pop.get('title')!r}, first frame {pop.get('first_frame')!r}, {pop.get('stale')} of "
          f"{pop.get('drawn')} frames with no page frame at the popup's size, show timeouts {pop.get('show_timeouts')}")
    fails = []
    if pop.get("title") != "earlynav loaded":
        fails.append(f"{case}: the page did not load (title {pop.get('title')!r}, want 'earlynav loaded')")
    if not pop.get("drawn"):
        fails.append(f"{case}: the popup was not drawn in 6 s")
    elif pop.get("first_frame", "").endswith("/0x0") or pop.get("stale"):
        fails.append(f"{case}: {pop.get('stale')} of {pop.get('drawn')} frames drawn with no page frame (white), "
                     f"first {pop.get('first_frame')!r}")
    return fails


def run_browsersc(case, golden):
    """browse_rsc() files a page asks for (scenes/browsersc, 50 ms lag). sheet: a cache entry made as TGMC makes
    spritesheet_chat.css (text2file, fcopy_rsc, fdel): OD's entry read the deleted file and sent nothing, and the chat
    asked for it each 0.5 s for the whole session. never: a file that never comes must give 404 at once; each ask
    blocked the browser's IO thread 100 ms. big: asked for just after its browse_rsc, data still on the way: OD gave
    404 at once (TGUI then tries again 0.5 s later)."""
    events = HERE.parent / "scenes" / case / "events_od.txt"
    events.unlink(missing_ok=True)
    odh("scene", case, 500, 400, "--od-only", "--wait", 0, "--server-cvar", "net.fakelagmin=0.05")
    deadline, text = time.time() + 15, ""
    while time.time() < deadline and "big=" not in text:
        text = events.read_text("utf-8", "replace") if events.exists() else ""
        time.sleep(0.1)
    print(f"  {case}: {text.strip()}")
    got = dict(x.split("=", 1) for x in text.strip().split(";") if "=" in x)
    if "big" not in got:
        return [f"{case}: no result from the page in 15 s: {text.strip()[:300]!r}"]
    fails = []
    if got.get("sheet") != "37px":
        fails.append(f"{case}: sheet style width {got.get('sheet')!r}, want '37px' (the fcopy_rsc'd stylesheet did not come)")
    never = [tuple(int(v) for v in x.split("/")) for x in got.get("never", "").split(",") if x]
    if any(s != 404 for s, _, _ in never):
        fails.append(f"{case}: a file that never comes gave {[s for s, _, _ in never]}, want 404 each time")
    slow = [ms for _, _, ms in never[1:] if ms >= 50]
    if slow:
        fails.append(f"{case}: asks after the first for a file that never comes took {slow} ms, want < 50: {got['never']}")
    s, n, ms = (int(v) for v in got["big"].split("/"))
    if s != 200 or n < 50000:
        fails.append(f"{case}: a file on its way gave {s} with {n} bytes after {ms} ms, want 200 and the whole file")
    return fails


def run_tguiload(case, golden):
    """TG-18: TGUI's first window for a remote player with none of its files (scenes/tguiload: a 2.9 MB bundle by
    browse_rsc(), loaded by a script tag that tries again after 0.5 s on an error). Link: 100 ms latency from the
    server and an uplink of 1500 KB/s (net.fakebandwidth). The file went in one message on the shared channel 0 (64
    packets in flight a round trip), and the browser gave up on it after 5 s: 404, then a second try. Ready after
    7.0-7.1 s, 2 tries (Linux client in WSL: 6.6 s, 2 tries). The warm open (the same files again) is a control.
    tguiloadslow: a 300 KB/s uplink. WEB-41: the client gave up 5 s after the last part of a file on its way (a
    404; the page's tries after that failed at once until a part came), and the server's 8 resource channels of 64
    packets each overfilled the uplink's 0.25 s queue (most packets dropped and sent again, no part for up to 6 s):
    ready after 12-35 s, up to 41 tries. The bundle is 2,587,819 bytes: 8.4 s at 300 KB/s (307,200 B/s), so the
    limit of 15 s is 1.8 times the link's time; now 9.9-10.7 s, 1 try. A file held up 7 s on its way (the client's
    acks dropped) must take 1 try too. A side window opened during the cold load waited for the bundle (12-18 s:
    the wait ran on CEF's IO thread, which serves every page); now 0.2-0.5 s, limit 3 s (popup and link time)."""
    slow = case == "tguiloadslow"
    events = HERE.parent / "scenes" / "tguiload" / "events_od.txt"
    events.unlink(missing_ok=True)
    p = Probe("odprobe")
    odh("scene", "tguiload", 400, 300, "--od-only", "--wait", 0, "--cvar", p.cvar, "--server-cvar", "net.fakelagmin=0.1",
        "--server-cvar", f"net.fakebandwidth={300 if slow else 1500}")

    def wait_opens(n, seconds):
        deadline, text = time.time() + seconds, ""
        while time.time() < deadline and text.count("open=") < n:
            text = events.read_text("utf-8", "replace") if events.exists() else ""
            time.sleep(0.1)
        return text

    text = wait_opens(2, 45 if slow else 30)
    if slow and text.count("open=") >= 2:
        # WEB-41: no part of a file on its way for 7 s (the client's acks dropped). The browser gave up 5 s after
        # the last part: 404, and each try after failed at once until a part came.
        p.command("stall")
        time.sleep(1)
        p.set_cvar("net.fakeloss", 1)
        try:
            time.sleep(7)
        finally:
            p.set_cvar("net.fakeloss", 0)
        text = wait_opens(3, 30)
    print(f"  {case}: {' | '.join(text.split())}")
    opens = [dict(x.split("=", 1) for x in line.split(";")) for line in text.split() if line.startswith("open=")]
    if len(opens) < 2:
        return [f"{case}: the page did not say ready twice in 30 s: {text.strip()!r}"]
    fails = []
    cold, warm = opens[0], opens[1]
    if cold.get("ok") != "true" or warm.get("ok") != "true":
        fails.append(f"{case}: the bundle ran with the wrong data: {opens}")
    if cold.get("tries") != "1":
        fails.append(f"{case}: the cold bundle took {cold.get('tries')} tries: the browser gave up on a file on its way")
    limit = 15000 if slow else 3500
    if float(cold["ms"]) > limit:
        fails.append(f"{case}: the cold window was ready after {cold['ms']} ms, want {limit} or less")
    if float(warm["ms"]) > 1000:
        fails.append(f"{case}: the warm window was ready after {warm['ms']} ms, want 1000 or less")
    if slow:
        stalled = opens[2] if len(opens) > 2 else {}
        if stalled.get("tries") != "1" or stalled.get("ok") != "true":
            fails.append(f"{case}: the file held up 7 s on its way: {stalled or 'the page was not ready in 30 s'}, "
                         "want 1 try: the browser gave up on it")
    side = next((dict(x.split("=", 1) for x in line.split(";")) for line in text.split() if line.startswith("side=")), None)
    if slow and (side is None or side.get("bundle") != "0"):
        fails.append(f"{case}: the side window was not ready while the cold bundle came: {side}")
    elif slow and (side.get("ok") != "true" or float(side["side"]) > 3000):
        fails.append(f"{case}: the side window was ready after {side['side']} ms with ok={side.get('ok')} while the "
                     "cold bundle came, want 3000 or less: its small file waited behind the bundle")
    return fails


def tguiscale_run(p, scale, zoom=None):
    """scenes/tguiscale at a UI scale: the page's report as a dict. zoom: page zoom level to set before the window
    hides, or "wheel" for Ctrl + 3 wheel notches (150 px: Chromium zooms a step per 120); the level after goes in
    the dict as 'zoom'."""
    events = HERE.parent / "scenes" / "tguiscale" / "events_od.txt"
    events.unlink(missing_ok=True)
    p.set_cvar("display.uiScale", scale)
    p.command("open")
    deadline, text = time.time() + 8, ""
    while time.time() < deadline and "place=" not in text:
        text = events.read_text("utf-8", "replace") if events.exists() else ""
        time.sleep(0.1)
    zoomed = None
    if zoom == "wheel":
        for _ in range(3):
            wheel = p.zoom_wheel("tgscale", 1)
        text = text.strip() + f";under={wheel.get('under')}"
        zoomed, deadline = wheel["level"], time.time() + 2
        while not zoomed and time.time() < deadline:  # Chromium zooms after the page let the wheel event go
            time.sleep(0.05)
            zoomed = p.zoom("tgscale")
    elif zoom == "read":  # then back to 100%: no zoom stays in the shared CEF profile
        zoomed = p.zoom("tgscale")
        p.zoom("tgscale", 0)
    elif zoom is not None:
        zoomed = p.zoom("tgscale", zoom)
    p.command('.winset "tgscale.is-visible=false"')
    if zoomed is not None:
        text = text.strip() + f";zoom={zoomed:.2f}"
    print(f"  tguiscale {scale}: {text.strip()}")
    return dict(x.split("=", 1) for x in text.strip().split(";") if "=" in x)


def run_tguiscale(case, golden):
    """TGUI's window geometry at UI scale 1.25 (scenes/tguiscale). TGUI gives winset size and pos in display pixels:
    CSS pixels times devicePixelRatio (OD's page has the UI scale as devicePixelRatio). It reads the place back as
    screenLeft/screenTop times devicePixelRatio. OD took the size as UI units, so the window and the page were 1.25
    times too big (the page 375x250 CSS pixels, not 300x200), and winget gave the size in UI units."""
    p = Probe("odprobe")
    odh("scene", case, 700, 500, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        for scale in (1.0, 1.25):
            got = tguiscale_run(p, scale)
            if "place" not in got:
                fails.append(f"{case} {scale}: no report from the page")
                continue
            if got.get("inner") != "300x200":
                fails.append(f"{case} {scale}: page {got.get('inner')} CSS px, want 300x200 (asked {got.get('asked')} display px, dpr {got.get('dpr')})")
            if got.get("winget") != got.get("asked"):
                fails.append(f"{case} {scale}: winget size {got.get('winget')}, want what was set: {got.get('asked')}")
            want_place = f"{round(100 * scale)},{round(80 * scale)}"
            if got.get("place") != want_place:
                fails.append(f"{case} {scale}: screenLeft/Top * dpr {got.get('place')}, want the pos set: {want_place}")
        # HARNESS-11: a page zoom (Ctrl+wheel: 1.1x) must not stay for the next page. CEF kept it per host in the
        # shared cache's Preferences; later clients got 1.1x pages. WebView2 (BYOND 516) resets it on navigation.
        zoomed = tguiscale_run(p, 1.0, zoom="wheel")
        if zoomed.get("zoom") != "0.52":
            fails.append(f"{case} zoom: Ctrl+wheel up gave page zoom {zoomed.get('zoom')}, want 0.52 (1.1x)")
        again = tguiscale_run(p, 1.0, zoom="read")
        if again.get("inner") != "300x200" or again.get("dpr") != "1" or again.get("zoom") != "0.00":
            fails.append(f"{case} zoom: next page {again.get('inner')} CSS px, dpr {again.get('dpr')}, zoom level "
                         f"{again.get('zoom')} after a zoom of 1.1, want 300x200, dpr 1, 0.00")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.set_cvar("display.uiScale", 0)
        except ProbeError:
            pass
    return fails


def decal_boil(frames):
    """Per pair of frames: (scroll in px, pixels that differ after that scroll, not the mob or the edge). The scroll is
    found from the magenta marks (no transform), which a whole-pixel scroll moves as one."""
    import numpy as np
    from PIL import Image
    margin = 40
    rows, prev = [], None
    for f in frames:
        a = np.asarray(Image.open(f).convert("RGB")).astype(np.int16)
        mark = ((a[:, :, 0] == 255) & (a[:, :, 1] == 0) & (a[:, :, 2] == 255)).sum(axis=0)
        if prev is not None:
            pa, pmark = prev
            w = a.shape[1]
            dx = min(range(-margin + 1, margin), key=lambda s: int(np.abs(pmark[margin + s:w - margin + s] - mark[margin:w - margin]).sum()))
            aa = pa[margin:-margin, margin + dx:w - margin + dx]
            bb = a[margin:-margin, margin:w - margin]
            white = (aa.min(axis=2) == 255) | (bb.min(axis=2) == 255)
            near = white.copy()
            for s in (-2, -1, 1, 2):
                near |= np.roll(white, s, axis=0) | np.roll(white, s, axis=1)
            rows.append((dx, int(((np.abs(aa - bb).sum(axis=2) > 0) & ~near).sum())))
        prev = (a, mark)
    return rows


def run_decalflicker(case, golden):
    """Turned decals stay the same while the view scrolls (scenes/decalflicker: TGMC turns each blood and oil decal at
    random; a turned or scaled sprite is drawn with bilinear filtering). OD drew the map at the eye's place to a
    fraction of a pixel during a glide, so each frame sampled such a sprite at another sub-pixel place: the decals
    flickered while the player walked. BYOND scrolls in whole pixels. The window is 704x704, the map at 2x: a frame
    must be the one before moved by whole pixels."""
    p = Probe("odprobe")
    odh("scene", case, 720, 743, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        p.wait_ready()
        # The view scrolls on 4 ticks of each 0.4 s step. A film of 60 frames (0.6 s) held 4 to 8 scrolls by where in
        # the step it started, and the suite's case order started it where it got 4. 150 frames hold 3 steps or more.
        dump = p.framedump(150, 60)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted((p.dir / "framedump").glob("*.png"))
    from PIL import Image
    if not frames or Image.open(frames[0]).size != (704, 704):
        return [f"{case}: want 704x704 frames, got {Image.open(frames[0]).size if frames else 'none'}"]
    rows = decal_boil(frames)
    moved = [n for dx, n in rows if dx]
    if len(moved) < 5:
        return [f"{case}: the view scrolled in {len(moved)} of {len(rows)} frame pairs, want 5 or more ({dump})"]
    bad = [n for n in moved if n]
    if bad:
        return [f"{case}: {len(bad)} of {len(moved)} scrolled frames changed more than the scroll "
                f"({sum(bad)} px; {[r for r in rows if r[0]][:8]}); see {p.dir / 'framedump'}"]
    return []


def run_topdownmix(case, golden):
    """T33 (TGMC Sulaco: a light stripe by the hull flickers while the player walks): TGMC's landing lights are on
    FLOOR_PLANE at layer 2.75, the floors at TOPDOWN_LAYER + 2, turf decals at + 4. In SIDE_MAP BYOND draws all layers
    from TOPDOWN_LAYER up over the others of the plane (scenes/topdownmix, byond.png: no lamp in any shot). OD sorted
    a pair with one topdown layer by tile rows: not one order (floor > lamp > decal of the row north > floor), so the
    lamps showed on some floors and not on others, other ones at each step. Each frame of the walk: no cyan."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    try:
        p.wait_ready()
        # The mob steps each 0.4 s from its login: 150 frames hold several steps
        dump = p.framedump(150, 40)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    import numpy as np
    from PIL import Image
    frames = sorted((p.dir / "framedump").glob("*.png"))
    if len(frames) < 5:
        return [f"{case}: {len(frames)} different frames, want 5 or more (the mob must walk; {dump})"]
    bad = []
    for f in frames:
        a = np.asarray(Image.open(f).convert("RGB")).astype(int)
        cyan = int(((a[..., 0] < 40) & (a[..., 1] > 215) & (a[..., 2] > 215)).sum())
        if cyan:
            bad.append(f"{f.name} {cyan // 1024} tiles")
    if bad:
        return [f"{case}: lamps (layer 2.75) drawn over topdown floors in {len(bad)} of {len(frames)} frames, "
                f"BYOND none: {bad[:4]}"]
    return []


def run_hudflash(case, golden):
    """RW-5 (RW: the HUD frame flashes on each mob move). scenes/hudflash: a 640x480 frame at
    "WEST-5:0,SOUTH:0" (magenta, alpha 128) over a 15x15 view; the mob walks, and each step sets
    client.mouse_pointer_icon (the same icon) 4 times: OD sends the client info each time. The client reset the map
    to the bare 15x15 view on each one, so a frame showed no frame (and its UI draw threw). Each filmed frame must
    show the frame on the left panel (off the view) and over the map, and the film must scroll."""
    p = Probe("odprobe")
    odh("scene", case, 656, 519, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = OUT / "scene_od_client.log"
    slog = server_log()

    def steps_logged():
        return re.findall(r"HUDFLASH (step|stop) (\d+) popups (\d)", slog.read_text("utf-8", "replace")) \
            if slog.exists() else []

    try:
        p.wait_ready()
        start = log.stat().st_size
        info0, steps0 = p.send("clientinfo"), steps_logged()
        dump = p.framedump(60, 60)
        # MISC-43: each step sets client.mouse_pointer_icon 4 times to the same icon and changes
        # client.show_popup_menus once by 3 sets in one tick. The client must get one message a step, with the
        # last value. OD sent one for each set: 7 a step.
        p.command("stopwalk")
        stop, end = None, time.time() + 3
        while stop is None and time.time() < end:
            stop = next((s for s in steps_logged() if s[0] == "stop"), None)
            time.sleep(0.05)
        info1 = p.send("clientinfo")
        while stop and info1.get("popups") != (stop[2] == "1") and time.time() < end:
            time.sleep(0.05)
            info1 = p.send("clientinfo")
        # PERF-16: no hold keys while the view moves; once the mob stands the frames are held again
        time.sleep(0.6)
        st0 = p.send("status")
        time.sleep(0.5)
        st1 = p.send("status")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    fails = []
    held = st1["frames_held"] - st0["frames_held"]
    shown = held + st1["frames_rendered"] - st0["frames_rendered"]
    if shown < 5 or held < shown * 0.8:
        fails.append(f"{case}: standing after the walk {held} of {shown} frames held, want 80% or more")
    if stop is None:
        fails.append(f"{case}: no HUDFLASH stop line in {slog}")
    else:
        steps = int(stop[1]) - (int(steps0[-1][1]) if steps0 else 0)
        got = info1["received"] - info0["received"]
        if abs(got - steps) > 1:
            fails.append(f"{case}: {got} client info messages for {steps} steps, want one a step (MISC-43)")
        if info1.get("popups") != (stop[2] == "1"):
            fails.append(f"{case}: client show_popup_menus {info1.get('popups')}, server {stop[2]} (last change lost)")
    with open(log, "rb") as f:
        f.seek(start)
        thrown = f.read().decode("utf-8", "replace").count("Caught exception while trying to draw")
    from PIL import Image
    frames = sorted((p.dir / "framedump").glob("*.png"))
    # The left panel is off the view: no turfs there (the grey floor under the frame has green 48). TG-45's glide pad
    # took the whole grown map for the view and drew turfs there too: on the even floor the film did not change.
    turfs = [f.name for f in frames if Image.open(f).convert("RGB").getpixel((20, 240))[1] > 24]
    if turfs:
        return fails + [f"{case}: turfs drawn in the panel off the view in {len(turfs)} of {len(frames)} kept frames "
                f"({turfs[:3]}; {p.dir / 'framedump'})"]
    if len(frames) < 10:
        return fails + [f"{case}: {len(frames)} different frames, want 10 or more (the mob must walk; {dump})"]
    if thrown:
        return fails + [f"{case}: the UI draw threw {thrown} times while the mob walked (frames lost; see {log})"]
    bad = []
    for f in frames:
        im = Image.open(f).convert("RGB")
        for x, y in ((40, 240), (200, 100)):
            r, g, b = im.getpixel((x, y))
            if not (r > 60 and b > 60 and g < r - 40):
                bad.append((f.name, x, y, (r, g, b)))
    if bad:
        return fails + [f"{case}: frame missing in {len({b[0] for b in bad})} of {len(frames)} kept frames: {bad[:4]} "
                f"({p.dir / 'framedump'})"]
    return fails


def run_charpreview(case, golden):
    """RW-8 (RW's character sheet preview: sprites about 4x too large and outside the preview box).
    scenes/charpreview copies the skin's character_preview_map (pos 310,230, size 172x192, icon-size 64) and the
    game's screen objects (a grey background "0,0 to 3,3", previews at 1,2 2,2 1,1 2,1 in red, green, blue, yellow).
    BYOND (scene shot): the 4x4 tile content at 64 px a tile, centred in the control and cut at its edges. OD before
    MISC-5 (1e3d99f8, 13878d39) made the control icon-size x view tiles large (960x960, past the window) and fitted
    the content to it: 7.5x, each preview 240 px."""
    p = Probe("odprobe")
    odh("scene", case, 516, 489, "--od-only", "--wait", 0, "--cvar", p.cvar)
    want = {(364, 294): (255, 0, 0), (428, 294): (0, 255, 0), (364, 358): (0, 0, 255), (428, 358): (255, 255, 0),
            (314, 234): (128, 128, 128), (478, 418): (128, 128, 128),
            (300, 300): (32, 0, 64), (490, 300): (32, 0, 64), (400, 225): (32, 0, 64), (400, 426): (32, 0, 64)}

    def off(a, b):
        return a is None or max(abs(x - y) for x, y in zip(a, b)) > 8

    got = {}
    end = time.time() + 10
    try:
        p.wait_ready()
        from PIL import Image
        while time.time() < end:
            p.framedump(1, 1)
            frames = sorted((p.dir / "framedump").glob("*.png"))
            im = Image.open(frames[-1]).convert("RGB")
            got = {xy: im.getpixel(xy) for xy in want}
            if not any(off(got[xy], c) for xy, c in want.items()):
                return []
            time.sleep(0.2)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    bad = {xy: (got.get(xy), c) for xy, c in want.items() if off(got.get(xy), c)}
    return [f"{case}: pixels (point: got, want) {bad}"]


def run_camfar(case, golden):
    """TG-5 (/tg/ camera console shows the turfs only). scenes/camfar: a screen object on the map control "cam" has
    5x5 turfs 67 tiles from the player in its vis_contents (as tg's camera console), a red crate and a blue mob on
    two of them. BYOND draws the turfs with what is on them (byond.png). OD sent only the turfs' map: the crate
    and the mob were outside the client's PVS, so the map showed bare floor."""
    p = Probe("odprobe")
    odh("scene", case, 496, 280, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def counts(im):
        # Only the cam map has red or blue
        px = im.load()
        red = blue = 0
        for x in range(0, im.width, 2):
            for y in range(0, im.height, 2):
                r, g, b = px[x, y]
                red += r > 180 and g < 80 and b < 80
                blue += b > 180 and r < 80 and g < 100
        return red, blue

    got = (0, 0)
    end = time.time() + 10
    try:
        p.wait_ready()
        from PIL import Image
        while time.time() < end:
            p.framedump(1, 1)
            frames = sorted((p.dir / "framedump").glob("*.png"))
            got = counts(Image.open(frames[-1]).convert("RGB"))
            if got[0] > 100 and got[1] > 100:
                return []
            time.sleep(0.2)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return [f"{case}: want the red crate and the blue mob on the cam map (over 100 px each, every 2nd px), got {got}"]


def run_visfar(case, golden):
    """TG-26 (PVS of vis_contents). scenes/visfar: a holder obj 67 tiles from the player has 40 off-map crates in its
    vis_contents. OD made each of them a global PVS override, so every client got all of them (/tg/: ~1,100 such
    movables, 6-7 % of the server main thread). Now they go with the holder: far from it the client has none of them,
    beside it (verb gonear) it gets all 40 and draws them (red)."""
    p = Probe("odprobe")
    odh("scene", case, 400, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def entities():
        return p.send("state")["counts"]["entities"]

    def red(im):
        px = im.load()
        return sum(1 for x in range(0, im.width, 2) for y in range(0, im.height, 2)
                   if px[x, y][0] > 180 and px[x, y][1] < 80 and px[x, y][2] < 80)

    try:
        p.wait_ready()
        # The client's entity count settles after the join (the map's first states)
        far, last, end = None, -1, time.time() + 5
        while time.time() < end:
            far = entities()
            if far == last:
                break
            last = far
            time.sleep(0.3)
        p.command("gonear")
        from PIL import Image
        near, px, end = far, 0, time.time() + 6
        while time.time() < end:
            near = entities()
            p.framedump(1, 1)
            px = red(Image.open(sorted((p.dir / "framedump").glob("*.png"))[-1]).convert("RGB"))
            if near - far >= 40 and px > 50:
                return []
            time.sleep(0.2)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return [f"{case}: want the 40 vis_contents crates sent only near their holder: entities far {far}, near {near} "
            f"(want 40 more), red px near {px} (want over 50)"]


def run_findpage(case, golden):
    """TG-21 (HTML windows have no Ctrl+F). scenes/findpage: browser "page" with "apple" 3 times. BYOND 516 (WebView2):
    Ctrl+F that the page does not take opens the find bar; typing finds (1/3), Enter goes on (2/3), Shift+Enter back,
    Esc closes it and the page has the keys again. Keys typed in the bar do not reach the page. A page that takes
    Ctrl+F itself (preventDefault) keeps it: no bar. OD sent Ctrl+F to the page and nothing more."""
    p = Probe("odprobe")
    odh("scene", case, 400, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def bar():
        return p.send("findbar", "page")

    def wait_bar(test, what, timeout=4):
        end = time.time() + timeout
        b = bar()
        while not test(b) and time.time() < end:
            time.sleep(0.05)
            b = bar()
        if not test(b):
            fails.append(f"{case}: {what}: bar {b}")
        return test(b)

    try:
        p.wait_ready()
        end = time.time() + 10
        while time.time() < end and p.focus().get("focus") != "mainwindow.page":
            time.sleep(0.1)
        p.js_eval("page", "keys", timeout=10)  # the page is up
        p.send("keycombo", "F", "ctrl")
        if not wait_bar(lambda b: b["open"], "Ctrl+F"):
            return fails
        keys0 = p.js_eval("page", "keys")
        p.keys("apple")
        if wait_bar(lambda b: b["count"] == 3 and b["active"] == 1, "typed apple, want 1/3"):
            p.keys("{ENTER}")
            wait_bar(lambda b: b["active"] == 2, "Enter, want 2/3")
            p.send("keycombo", "Return", "shift")
            wait_bar(lambda b: b["active"] == 1, "Shift+Enter, want 1/3")
        if (keys1 := p.js_eval("page", "keys")) != keys0:
            fails.append(f"{case}: the page got the keys typed in the bar ({keys0} -> {keys1} keydowns)")
        p.keys("{ESC}")
        wait_bar(lambda b: not b["open"], "Esc")
        if (f := p.focus().get("focus")) != "mainwindow.page":
            fails.append(f"{case}: focus after Esc {f}, want the page")
        # The page takes Ctrl+F: its keydown answer comes back before the script's, so the bar would be open by then
        p.js_eval("page", "block = true")
        p.send("keycombo", "F", "ctrl")
        p.js_eval("page", "keys")
        if bar()["open"]:
            fails.append(f"{case}: the page took Ctrl+F (preventDefault), but the find bar opened")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_browserclear(case, golden):
    """TG-1 (/tg/ escape menu not see-through). scenes/browserclear: floor #C83C14 under three browser controls.
    "menu" has inner-background-color transparent (as tg's mapwindow.escape_menu): its page's top half is
    rgba(0,0,0,0.5), the bottom half clear, so the floor must show through (half dark, then whole). "plain" (none)
    must be white, "blue" (#0000ff) blue, under pages with a clear background (BYOND ref, inner-background-color).
    OD drew every browser on white: the menu was opaque.
    The half dark part: BYOND blends in sRGB bytes, (100,30,10); Robust's UI pass blends in linear light,
    (146,41,11). Not the same (known gap, see TG-1), so that point only has to be dark floor, not white or black."""
    p = Probe("odprobe")
    odh("scene", case, 400, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    want = {(100, 60): (120, 35, 10), (100, 240): (200, 60, 20), (300, 75): (255, 255, 255), (300, 225): (0, 0, 255)}
    room = {(100, 60): 30}

    def off(a, b, xy=None):
        return a is None or max(abs(x - y) for x, y in zip(a, b)) > room.get(xy, 8)

    got = {}
    end = time.time() + 10
    try:
        p.wait_ready()
        from PIL import Image
        while time.time() < end:
            p.framedump(1, 1)
            frames = sorted((p.dir / "framedump").glob("*.png"))
            im = Image.open(frames[-1]).convert("RGB")
            got = {xy: im.getpixel(xy) for xy in want}
            if not any(off(got[xy], c, xy) for xy, c in want.items()):
                return []
            time.sleep(0.2)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    bad = {xy: (got.get(xy), c) for xy, c in want.items() if off(got.get(xy), c, xy)}
    return [f"{case}: pixels (point: got, want) {bad}"]


def prompts_now():
    """The open prompts of the scene client (prompt hook's prompts.json)"""
    f = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / slot_name("odprompt") / "prompts.json"
    try:
        return json.loads(f.read_text("utf-8")).get("prompts", [])
    except (OSError, ValueError):
        return []


def run_obcannon(case, golden):
    """T22 (TGMC: the orbital cannon is drawn in the wrong place). scenes/obcannon -D SIDE: TGMC's cannon, a 128x96
    icon with bound_y 64, in SIDE_MAP. BYOND 516 (scene shot, also TOPDOWN) draws the icon at its loc, as with no
    bounds; OD moved it up by bound_y, two tiles. Cannon at 2,2 (mapped) and 6,7 (new()), view 5 around 6,6."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar, "-D", "SIDE")
    got = {}
    try:
        s = p.wait_ready(timeout=20)
        for _ in range(40):
            got = {x["name"]: x for x in s["sprites"] if x["name"] in ("cannon", "cannon2", "tray2")}
            if len(got) == 3:
                break
            time.sleep(0.1)
            s = p.screen()
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    fails = []
    tile = s["width"] / 11
    # name: (x, y) of its loc and its pixel offset; the view is x 1..11, y 11..1 from the top left
    for name, (x, y), (px, py) in (("cannon", (2, 2), (0, 0)), ("cannon2", (6, 7), (0, 0)), ("tray2", (7, 8), (-6, -9))):
        sp = got.get(name)
        if not sp:
            fails.append(f"{case}: {name} not drawn")
            continue
        want = ((x - 1) * tile + px * tile / 32, (11 - y + 1) * tile - sp["h"] - py * tile / 32)
        if abs(sp["x"] - want[0]) > 1 or abs(sp["y"] - want[1]) > 1:
            fails.append(f"{case}: {name} drawn at {sp['x']},{sp['y']}, want {want[0]:.0f},{want[1]:.0f} (its loc)")
    return fails


def run_alerttext(case, golden):
    """alert() and input() windows fit their message (scenes/alerttext, BYOND sizes in golden/client_alerttext.json).
    TGMC's VV edit alert: OD's window was narrower than the one line of text, so both ends were cut off ("diting this
    v... continue"); a long message did not wrap. BYOND wraps an alert's text at 387 px and an input()'s at its
    width (302 inside). This font is wider than BYOND's, so sizes differ a little: the checks are that the text fits,
    that long texts wrap, and the places where the widths are the same."""
    want = json.loads((HERE / "golden" / f"client_{case}.json").read_text("utf-8"))
    odh("scene", case, 400, 300, "--od-only", "--wait", 0)
    got = {}
    end = time.time() + 15
    while time.time() < end and len(got) < len(want):
        got = {q["title"]: q for q in prompts_now() if q.get("title") in want and q.get("client")}
        time.sleep(0.1)
    fails = []
    for title, by in want.items():
        q = got.get(title)
        if not q:
            fails.append(f"{case}: {title}: no prompt")
            continue
        cw, ch = q["client"]
        static = next((c for c in q["controls"] if c[0] == "Static"), None)
        if not static or len(static) < 8:
            fails.append(f"{case}: {title}: no message size from the prompt hook")
            continue
        _, _, sx, sy, sw, sh, need_w, need_h = static
        if need_w > sw + 1 or need_h > sh + 1 or sx < 0 or sx + sw > cw + 1:
            fails.append(f"{case}: {title}: message needs {need_w}x{need_h}, has {sw}x{sh} at x {sx} in a {cw} px "
                         f"wide window (cut off)")
        for c in q["controls"]:
            if c[0] == "Button" and (c[2] < 0 or c[2] + c[4] > cw or c[3] + c[5] > ch):
                fails.append(f"{case}: {title}: button {c[1]} at {c[2]},{c[3]} outside the {cw}x{ch} window")
        if title in ("A3", "A6", "A7") and sh < 30:
            fails.append(f"{case}: {title}: message {sh} px high, want more than one line (BYOND wraps it)")
        if title in ("A3", "A6") and cw > by["client"][0] * 1.2:
            fails.append(f"{case}: {title}: window {cw} px wide, BYOND {by['client'][0]} (it wraps at 387 px)")
        if title == "A7" and cw != by["client"][0]:
            fails.append(f"{case}: {title}: input() window {cw} px wide, BYOND keeps {by['client'][0]}")
        if title == "A1":
            mine = [(c[1], c[2], c[3]) for c in q["controls"] if c[0] == "Button"]
            theirs = [(c[1], c[2], c[3]) for c in by["controls"] if c[0] == "Button"]
            if cw != by["client"][0] or any(a[0] != b[0] or abs(a[1] - b[1]) > 1 or a[2] != b[2] for a, b in zip(mine, theirs)):
                fails.append(f"{case}: {title}: window {cw} wide, buttons {mine}; BYOND {by['client'][0]}, {theirs}")
    return fails


def run_wintitle(case, golden):
    """The title bar of browse() popups, alert() and input() windows (scenes/wintitle, BYOND titles in
    golden/client_wintitle.json). BYOND leaves the bar empty when there is no title. It must not show the window's
    internal name (/tg/'s "Fix chat" verb) or "OpenDream"."""
    want = json.loads((HERE / "golden" / f"client_{case}.json").read_text("utf-8"))
    p = Probe("odprobe")
    odh("scene", case, 500, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    pops, wingets, prompts = {}, {}, {}
    try:
        p.wait_ready()
        end = time.time() + 20
        while time.time() < end and not set(want["prompts"]) <= set(prompts):
            prompts = {q["message"].split("\n")[0]: q["title"] for q in prompts_now()}
            time.sleep(0.1)
        pops = {x["name"]: x["title"] for x in p.popups()}
        wingets = dict(re.findall(r"WINTITLE (\w+) '(.*)'", log.read_text("utf-8", "replace")))
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    fails = []
    for kind, got, titles in (("popup", pops, want["popups"]), ("winget of", wingets, want["popups"]),
                              ("prompt", prompts, want["prompts"])):
        for name, title in titles.items():
            if got.get(name) != title:
                fails.append(f"{case}: {kind} {name}: title {got.get(name)!r}, BYOND {title!r}")
    return fails


def run_dblclick(case, golden):
    """Double clicks (scenes/dblclick), sent as OS mouse buttons through the input manager (probe mouseat).
    T21: a double click on an item of an input() list chooses it, as BYOND's list box; two clicks 0.7 s apart only
    select. OD needed OK. G1: a page in a browser gets dblclick, and click events with detail 1 then 2 (TGUI lists
    choose on dblclick); OD sent every press to CEF with a click count of 1."""
    events = HERE.parent / "scenes" / case / "events_od.txt"
    events.unlink(missing_ok=True)
    p = Probe("odprobe")
    odh("scene", case, 500, 400, "--od-only", "--wait", 0, *SCENE_CVARS)
    fails = []
    try:
        p.wait_ready()

        def open_list():
            p.command("pick")
            end = time.time() + 5
            while time.time() < end:
                for pr in prompts_now():
                    if pr.get("type") == "ListPrompt":
                        box = next(c for c in pr["controls"] if c[0] == "ListBox")
                        return pr["id"], box
                time.sleep(0.05)
            raise ProbeError("no list prompt in 5 s")

        def picked(timeout):
            end = time.time() + timeout
            while time.time() < end:
                text = events.read_text("utf-8", "replace") if events.exists() else ""
                if text.strip():
                    return text.strip()
                time.sleep(0.05)
            return ""

        # Two clicks 0.7 s apart on "gamma": selected, not chosen
        pid, box = open_list()
        x, row = box[2] + 40, lambda i: box[3] + 15 * i + 8
        p.send("mouseat", f"prompt:{pid}", x, row(2), "left")
        time.sleep(0.7)
        p.send("mouseat", f"prompt:{pid}", x, row(2), "left")
        if picked(1):
            fails.append(f"{case}: two clicks 0.7 s apart chose: {events.read_text()!r}")
        sel = next((pr.get("selected") for pr in prompts_now() if pr["id"] == pid), None)
        if sel != 2:
            fails.append(f"{case}: after two slow clicks on gamma the selected item is {sel}, want 2 (a second click "
                         f"must not take the selection away)")
        p.send("mouseat", f"prompt:{pid}", x, row(1), "left", 2)
        got = picked(3)
        if got != "pick=beta;":
            fails.append(f"{case}: a double click on beta gave {got!r}, want 'pick=beta;' (the list takes it, as OK)")

        # The browse() popup's page
        end = time.time() + 10
        while time.time() < end and not any(x["name"] == "dbltest" and x["drawn"] for x in p.popups()):
            time.sleep(0.1)
        p.send("mouseat", "dbltest", 100, 80, "left", 2)
        time.sleep(0.5)
        page = p.js_eval("dbltest", "clicks + '/' + dbl + '/' + details.join(',')")
        if page != "2/1/1,2":
            fails.append(f"{case}: page events after a double click (clicks/dblclick/details) {page!r}, want '2/1/1,2'")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_relog(case, golden):
    """MISC-46 (issue #3, RW): a client that joins with the icon files on its disk (every join after the first,
    so each reconnect) drew the turfs and no object. The list of all looks is big and came after the first map
    state; its sprites read their icons from disk at once, before the client info gave the world icon size (0): the
    size was NaN, the lookup tree kept no box for them, and the map found none. scenes/relog (3000 looks): the
    first client gets the files, a new client process (Player2) must draw the same objects; then objects made and
    deleted by Player2 must come and go on both."""
    p1, p2 = Probe("odprobe"), Probe("odprobeB", timeout=10)
    odh("scene", "relog", 400, 400, "--od-only", "--wait", 0, "--cvar", p1.cvar)
    want = {"rock", "door", "holder", "visitem"}

    def names(p):
        return {str(s.get("name")) for s in p.screen()["sprites"]}

    def wait_names(p, test, secs=8):
        got, end = set(), time.time() + secs
        while time.time() < end:
            try:
                got = names(p)
                if test(got):
                    break
            except ProbeError:
                pass
            time.sleep(0.1)
        return got

    fails = []
    got = wait_names(p1, lambda n: want <= n, 10)
    if not want <= got:
        return [f"{case}: the first client drew {sorted(got)}, want {sorted(want)} among them"]
    odh("od-client", ".", "--scene", "--second", "--username", "Player2", "--no-wait", "--cvar", p2.cvar)
    try:
        p2.wait_ready()
        got = wait_names(p2, lambda n: want <= n)
        print(f"  {case}: new client drew {sorted(got)}")
        if not want <= got:
            fails.append(f"{case}: a new client with the icons on disk drew {sorted(got)}, no {sorted(want - got)}")
        p2.command("deldoor")
        for who, p in (("first", p1), ("new", p2)):
            if "door" in wait_names(p, lambda n: "door" not in n, 5):
                fails.append(f"{case}: the {who} client still draws the door the new player deleted")
        p2.command("away 2")
        for who, p in (("first", p1), ("new", p2)):
            if "late" not in wait_names(p, lambda n: "late" in n, 5):
                fails.append(f"{case}: the {who} client does not draw the objects the new player made")
        p2.command("unlate")
        for who, p in (("first", p1), ("new", p2)):
            if "late" in wait_names(p, lambda n: "late" not in n, 5):
                fails.append(f"{case}: the {who} client still draws the deleted objects")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            odh("stop", "od-client2")
        except RuntimeError:
            pass
    return fails


def run_twoclients(case, golden):
    """Two clients on this machine in one game (scenes/emailui; the second through odh.py od-client --second). Each
    must get its own folder for browse() files: both used Cache/<server>, wrote the same files at once, and one lost
    its chat page ("already exists"; seen with two TGMC clients). Then the Personal Computer's links, clicked by
    each player in turn, must update the page of both (T17 path; passes)."""
    p1, p2 = Probe("odprobe"), Probe("odprobeB")
    odh("scene", "emailui", 500, 400, "--od-only", "--wait", 0, "--cvar", p1.cvar)
    odh("od-client", ".", "--scene", "--second", "--username", "Player2", "--no-wait", "--cvar", p2.cvar)
    fails = []
    try:
        p1.wait_ready()
        p2.wait_ready()
        for p in (p1, p2):
            p.command("use")
        end = time.time() + 10
        while time.time() < end and not all(any(x["name"] == "email" and x["drawn"] for x in p.popups()) for p in (p1, p2)):
            time.sleep(0.1)
        dirs = []
        for log in (HERE.parent / "out" / "scene_od_client.log", HERE.parent / "out" / "od_client2.log"):
            # The last one: the reused client's log holds the scenes before (on other ports)
            m = re.findall(r"Cache directory is (\S+)", log.read_text("utf-8", "replace"))
            dirs.append(m[-1] if m else None)
        if None in dirs or dirs[0] == dirs[1]:
            fails.append(f"{case}: browse() file folders of the two clients {dirs}, want two different folders")

        def page(p):
            return p.js_eval("email", "document.getElementById('screen').innerText")

        def click(p, name):
            pos = p.js_eval("email", "(function(){var a=Array.from(document.querySelectorAll('a')).find(function(a)"
                            "{return a.innerText=='%s'});if(!a)return 'none';var r=a.getBoundingClientRect();"
                            "return Math.round(r.x+r.width/2)+','+Math.round(r.y+r.height/2)})()" % name)
            if pos == "none":
                return False
            p.send("mouseat", "email", *pos.split(","), "left")
            return True

        for who, p, link, want in (("second", p2, "Inbox", "1"), ("second", p2, "Close", "0"),
                                   ("first", p1, "Inbox", "1"), ("first", p1, "Close", "0")):
            got = None
            end = time.time() + 6
            while time.time() < end and not click(p, link):
                time.sleep(0.2)
            while time.time() < end:
                got = (page(p1), page(p2))
                if got == (want, want):
                    break
                time.sleep(0.2)
            if got != (want, want):
                fails.append(f"{case}: after the {who} player clicked {link}: screens {got}, want both {want}")
                break
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            odh("stop", "od-client2")
        except RuntimeError:
            pass
    return fails


_SLOWTICK_RUN = {}


def slowtick_scene():
    """scenes/slowtick once for the cases that read it: (server log text, stall file text or None). The scene: a z
    level added, two slow ticks 0.2 s apart, then a forced gen2 GC; health lines every 2 s."""
    if _SLOWTICK_RUN:
        return _SLOWTICK_RUN["log"], _SLOWTICK_RUN["stalls"]
    folder = OUT / slot_name("stalls")
    import shutil
    shutil.rmtree(folder, ignore_errors=True)
    odh("scene", "slowtick", 400, 400, "--od-only", "--wait", 0,
        "--server-cvar", f"opendream.stall_log_dir={folder}", "--server-cvar", "opendream.health_log_secs=2")
    log = server_log()
    end = time.time() + 20
    text = ""
    while time.time() < end:
        text = log.read_text("utf-8", "replace")
        if "SLOWTICK gc" in text and text.count("Health ") >= 2:
            break
        time.sleep(0.2)
    time.sleep(0.5)
    text = log.read_text("utf-8", "replace")
    files = list(folder.glob("stalls_*.txt")) if folder.exists() else []
    _SLOWTICK_RUN.update(log=text, stalls=files[0].read_text("utf-8", "replace") if files else None)
    return _SLOWTICK_RUN["log"], _SLOWTICK_RUN["stalls"]


def run_slowtick(case, golden):
    """PERF-12: a tick of ~0.6 s of DM work (scenes/slowtick) gives one "Slow tick" warning on the server (engine,
    server.slow_tick_ms, on by default) with the tick's parts, GC, memory load, and the DM procs sampled while it ran:
    the spinning proc and its callers. A hosted round's log had only "Cannot keep up!" (at most one per 15 s).
    The second slow tick 0.2 s later gets no line of its own (one per 5 s)."""
    text, _ = slowtick_scene()
    lines = [l for l in text.splitlines() if "srv: Slow tick" in l]
    print(f"  {case}: {lines[0] if lines else None}")
    if not lines:
        return [f"{case}: no Slow tick line after the slow tick"]
    fails = []
    if len(lines) != 1:
        fails.append(f"{case}: {len(lines)} Slow tick lines for two slow ticks 0.2 s apart, want 1 (one per 5 s)")
    for want in ("work ", "content ", "GC +", "memory load", "DM tick", "/proc/slowtick_spin", "/proc/slowtick_outer"):
        if want not in lines[0]:
            fails.append(f"{case}: the slow tick line lacks {want!r}")
    return fails


def run_stallfile(case, golden):
    """PERF-12: every slow tick goes to the stall file (opendream.stall_log, next to the server log; here
    opendream.stall_log_dir), with no 5 s limit: both slow ticks of scenes/slowtick, each with its parts, GC and
    memory, players, the MC subsystem whose fire() ran, the events of the minute before (the z level added), and the
    sampled DM stacks with file:line and sample counts."""
    _, stalls = slowtick_scene()
    if stalls is None:
        return [f"{case}: no stall file"]
    entries = [e for e in stalls.split("=== ") if e.strip("﻿ \r\n")]
    print(f"  {case}: {len(entries)} entries; first:\n" + (entries[0][:1500] if entries else ""))
    fails = []
    spins = [e for e in entries if "/proc/slowtick_spin" in e]
    if len(spins) < 2:
        fails.append(f"{case}: {len(spins)} entries with the spinning proc, want 2 (both slow ticks)")
    for want in ("since the last tick", "work ", "GC since the last tick", "memory load", "players 1",
                 "subsystem /datum/controller/subsystem/stalltest", "z levels 1 -> 2", "x  ", "scene.dm:"):
        if spins and want not in spins[0]:
            fails.append(f"{case}: the stall entry lacks {want!r}")
    return fails


def run_gclog(case, golden):
    """PERF-12: each gen2 GC (and each induced, low-memory or 100 ms one) is a server log line of its own
    (opendream.gc_log): kind, reason, pause, heap before -> after, memory load. scenes/slowtick forces a blocking
    gen2 (__od_gc_heap: GC.Collect(2, Forced))."""
    text, _ = slowtick_scene()
    lines = [l for l in text.splitlines() if "opendream.gc:" in l]
    gen2 = [l for l in lines if " gen2 blocking, induced" in l]
    print(f"  {case}: {len(lines)} GC lines; " + (gen2[0] if gen2 else "no forced gen2 line"))
    if not gen2:
        return [f"{case}: no line for the forced gen2 GC (GC lines: {lines[:3]})"]
    if not re.search(r"pause \d+ ms, heap \d+ -> \d+ MB, memory load \d+ %", gen2[0]):
        return [f"{case}: the gen2 line lacks pause / heap before -> after / memory load: {gen2[0]}"]
    return []


def run_stategap(case, golden):
    """PERF-12: the client logs a line when no game state came for 250 ms (opendream.state_gap_log_ms): how long, ping,
    states a second before, its own longest frame in the gap and whose stall it was. scenes/slowtick stalls the
    server 0.6 s twice: the client's frames stay short, so "the server or the link stalled"."""
    slowtick_scene()
    text = (OUT / "scene_od_client.log").read_text("utf-8", "replace")
    lines = [l for l in text.splitlines() if "No game state for" in l]
    print(f"  {case}: {len(lines)} lines; " + (lines[0] if lines else ""))
    if not lines:
        return [f"{case}: no 'No game state' line in the client log after two server stalls of 0.6 s"]
    ok = [l for l in lines if re.search(r"No game state for (\d+) ms: ping -?\d+ ms, \d+ states in the second before, "
                                        r"longest client frame in the gap \d+ ms \(the server or the link stalled\)", l)
          and int(re.search(r"for (\d+) ms", l).group(1)) >= 450]
    if len(ok) < 2:
        return [f"{case}: {len(ok)} lines for a server stall of 450 ms or more with short client frames, want 2: {lines[:3]}"]
    return []


def run_healthlog(case, golden):
    """PERF-12: a health line in the server log each opendream.health_log_secs (60 by default; 2 here): tick work
    median / p99 / max, longest loop, slow ticks, GC counts and pause, heap, committed, memory load, entities,
    appearances, players, KB/s sent, icon decodes (PERF-48). The whole line must match, so a new field is noticed. The interval with the two slow ticks must count them."""
    text, _ = slowtick_scene()
    lines = [l for l in text.splitlines() if "opendream.health: Health" in l]
    print(f"  {case}: {len(lines)} lines; " + (lines[-1] if lines else ""))
    fails = []
    if len(lines) < 2:
        return [f"{case}: {len(lines)} health lines in the run, want 2 or more (every 2 s)"]
    pattern = (r"Health \d+ s: ticks \d+, work ms median [\d.]+ p99 [\d.]+ max [\d.]+, loop max \d+ ms, slow \d+; "
               r"GC \+\d+/\+\d+/\+\d+ pause \d+ ms; heap \d+ MB, committed \d+ MB, memory load \d+ %; entities \d+, "
               r"appearances \d+, players \d+, sent \d+ KB/s, entities re-sent \d+; "
               r"icons decoded \d+ \(again \d+\), held \d+ MB; this log [\d.]+ us a tick$")
    bad = [l for l in lines if not re.search(pattern, l)]
    if bad:
        fails.append(f"{case}: a health line not in the format: {bad[0]}")
    if not any(re.search(r"slow [12];", l) for l in lines):
        fails.append(f"{case}: no health line counted the slow ticks")
    return fails


def run_bigjoin(case, golden):
    """PERF-12: a join in a world of 90,000 appearances (scenes/bigjoin; /tg/ has 75,000). The server made the table
    of all appearances for the new client on the game thread (/tg/: 130-550 ms, ~50 MB, and the first join read every
    icon file to hash it). The game thread time of each table (server log) must stay short; the longest loop (gap +
    tick, server tick log; 50 ms is an idle tick here, the first join also JITs) is a loose guard.
    Before the fix: table 72-76 ms and 38-41 ms, loop 150 ms; after: 4-19 ms, loop 96-131 ms."""
    ticks = OUT / slot_name("bigjoin_ticks.tsv")
    ticks.unlink(missing_ok=True)
    p1, p2 = Probe("odprobe"), Probe("odprobeB")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p1.cvar,
        "--server-cvar", f"opendream.tick_log={ticks}")
    fails = []
    try:
        p1.wait_ready()
        odh("od-client", ".", "--scene", "--second", "--username", "Player2", "--no-wait", "--cvar", p2.cvar)
        p2.wait_ready()
        time.sleep(1.5)  # the tick log is written each second
        rows = [ln.split("\t") for ln in ticks.read_text("utf-8-sig").splitlines()[1:]]
        worst = max(((float(r[1]) + float(r[2]), r[0]) for r in rows if len(r) > 2), default=(0, "-"))
        log = server_log().read_text("utf-8", "replace")
        # Game thread ms of each table: "icons A ms, appearances B ms" before the fix, "list A ms, icons B ms" after
        tables = []
        for m in re.finditer(r"appearances to new player \S+: icons (\d+) ms, appearances (\d+) ms|"
                             r"Table of \d+ appearances .*?: list (\d+) ms, icons (\d+) ms", log):
            g = m.groups()
            tables.append(int(g[0] or g[2]) + int(g[1] or g[3]))
        tables = tables[-2:]
        print(f"  {case}: table ms on the game thread {tables}; {len(rows)} ticks, longest loop {worst[0]:.0f} ms at {worst[1]} s")
        if len(tables) < 2 or max(tables) > 40:
            fails.append(f"{case}: tables took {tables} ms of the game thread (two joins), want at most 40 each")
        if worst[0] > 250:
            fails.append(f"{case}: a loop of {worst[0]:.0f} ms (gap + tick) at {worst[1]} s, want at most 250")
    except (ProbeError, OSError) as e:
        fails.append(f"{case}: {e}")
    finally:
        try:
            odh("stop", "od-client2")
        except RuntimeError:
            pass
    return fails


def run_relaunch(case, golden):
    """tgchat's relaunch button (scenes/relaunch, G16): the page goes to byond://<server> and then sends .quit.
    BYOND starts a new client on that server and the old one quits; OD only quit, so the button closed the game.
    The client must stay and join again (a second login), and .reconnect must join again too."""
    events = HERE.parent / "scenes" / case / "events_od.txt"
    events.unlink(missing_ok=True)
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def logins(want, secs=15):
        end = time.time() + secs
        n = 0
        while time.time() < end:
            n = (events.read_text("utf-8", "replace") if events.exists() else "").count("login;")
            if n >= want:
                break
            time.sleep(0.2)
        return n

    try:
        p.wait_ready()
        end = time.time() + 10
        url = "null"
        while time.time() < end and url in ("null", ""):
            try:
                url = p.js_eval("relaunch", "url")
            except ProbeError:
                pass
            time.sleep(0.2)
        if url in ("null", ""):
            return [f"{case}: the page got no url from winget"]
        p.send("js", "relaunch", "relaunch()")
        if (n := logins(2)) < 2:
            alive = "alive" if subprocess.run(["tasklist", "/FI", f"PID eq {json.loads(STATE.read_text()).get('scene_od_client')}"],
                                              capture_output=True, text=True).stdout.count("OpenDreamClient") else "exited"
            return [f"{case}: after the relaunch button: {n} login(s), want 2 (the client {alive})"]
        end = time.time() + 20
        while time.time() < end and p.send("status")["runlevel"] != "InGame":
            time.sleep(0.2)
        time.sleep(1)
        p.command(".reconnect")
        if (n := logins(3)) < 3:
            return [f"{case}: after .reconnect: {n} logins, want 3"]
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return []

def run_iframestore(case, golden):
    """BUBBER-6: tgui's chat storage (common/storage.ts) reads the storage address from the page's tgui:storagecdn
    meta, puts a hidden iframe from it on the page and does a HEAD fetch of it. The iframe must post 'ready'
    (IndexedDB open) and the HEAD must give 200, or the chat falls back to hubStorage ("[Storage] Falling back to
    hubStorage"). OD emptied the meta in every page, and Chromium's Local Network Access left requests from our
    pages to localhost with no answer. The iframe page comes from a local http server on a fixed slot port (one
    origin, so IndexedDB carries over), with Access-Control-Allow-Origin: * as GitHub Pages sends. After .quit and a
    new client, the values stored in IndexedDB and hubStorage must come back (costs one client start).
    ODH_IFRAMESTORE_URL tries another address (a manual check, not for normal runs)."""
    import http.server, threading, uuid

    class Handler(http.server.SimpleHTTPRequestHandler):
        def __init__(self, *a, **k):
            super().__init__(*a, directory=str(SCENES / case), **k)

        def end_headers(self):
            self.send_header("Access-Control-Allow-Origin", "*")
            super().end_headers()

        def log_message(self, *a):
            pass

    port = ports.port(26425)
    srv = http.server.ThreadingHTTPServer(("127.0.0.1", port), Handler)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    url = os.environ.get("ODH_IFRAMESTORE_URL") or f"http://localhost:{port}/iframe.html"
    p = Probe("odprobe")

    def run(token):
        (SCENES / case / "cdn.txt").write_text(f"{url}\n{token}", "utf-8")
        odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
        p.wait_ready()
        st, end = {}, time.time() + 8
        while time.time() < end:
            try:
                st = json.loads(p.js_eval("store", "JSON.stringify(st)"))
            except (ProbeError, ValueError):
                st = {}
            if st.get("head") and st.get("hubprev") and (st.get("now") or st.get("head") != "200"):
                break
            time.sleep(0.1)
        print(f"  {case}: page state {st}")
        return st

    def cef_cache_dir():
        log = OUT / "scene_od_client.log"
        found = re.findall(r"locked CEF cache directory (\d+)", log.read_text("utf-8", "replace")) if log.exists() else []
        return found[-1] if found else None

    one, two = uuid.uuid4().hex[:8], uuid.uuid4().hex[:8]
    fails = []
    try:
        st = run(one)
        if st.get("cdn") != url:
            return [f"{case}: the page's tgui:storagecdn meta is {st.get('cdn')!r}, the server sent {url}"]
        if st.get("head") != "200":
            fails.append(f"{case}: HEAD fetch of {url} gave {st.get('head')!r}, want 200")
        if not st.get("ready"):
            fails.append(f"{case}: the storage iframe sent no 'ready' (loads {st.get('load')}, error {st.get('err')!r})")
        elif st.get("now") != one:
            fails.append(f"{case}: IndexedDB in the iframe: stored {one}, read back {st.get('now')!r}")
        if fails:
            return fails
        # .quit closes the client as a player does; the next client must read both values back
        pid = scene_state().get("scene_od_client")
        p.command(".quit")
        end = time.time() + 15
        while time.time() < end and pid and subprocess.run(["tasklist", "/FI", f"PID eq {pid}", "/NH"],
                                                           capture_output=True, text=True).stdout.count(str(pid)):
            time.sleep(0.2)
        dir_one = cef_cache_dir()
        st = run(two)
        # CEF caches are shared by all clients on the machine (first free one), so a client beside ours can take
        # the cache of the first run
        if dir_one != cef_cache_dir():
            print(f"  {case}: SKIP the restart check: CEF cache {dir_one}, then {cef_cache_dir()}")
            return fails
        if st.get("prev") != one:
            fails.append(f"{case}: iframe IndexedDB after a client restart: {st.get('prev')!r}, want {one}")
        if st.get("hubprev") != one:
            fails.append(f"{case}: hubStorage after a client restart: {st.get('hubprev')!r}, want {one}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        srv.shutdown()
        srv.server_close()
    return fails


def run_playerpanel(case, golden):
    """TG-6: admin player panels as raw browse() HTML (scenes/playerpanel). /tg/'s Player Panel sets no colours:
    black on white. Bubberstation's Show Player Panel asks for color-scheme "light dark": with a dark OS theme,
    light text on a dark page. OD drew that page white on white (see below). The second check only tests
    something with a dark Windows app theme (it prints "dark theme")."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    expr = ("(function(){function c(e){var s=getComputedStyle(e);return s.color+'/'+s.backgroundColor}"
            "return JSON.stringify({body:c(document.body),title:c(document.getElementById('title')),"
            "row:c(document.getElementById('search1')),input:c(document.getElementById('filter')),"
            "root:getComputedStyle(document.documentElement).colorScheme,"
            "dark:matchMedia('(prefers-color-scheme: dark)').matches,mode:document.compatMode})})()")
    st = {}
    try:
        p.wait_ready()
        end = time.time() + 8
        while time.time() < end and not st:
            try:
                st = json.loads(p.js_eval("players", expr))
            except (ProbeError, ValueError):
                time.sleep(0.2)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: {st}")
    if not st:
        return [f"{case}: no answer from the players page"]
    fails = []
    for k in ("body", "title", "row"):
        color = st[k].split("/")[0]
        if color != "rgb(0, 0, 0)":
            fails.append(f"{case}: {k} text colour {color}, want the default black (rgb(0, 0, 0))")
    if st["input"].split("/")[1] not in ("rgb(255, 255, 255)", "rgba(0, 0, 0, 0)"):
        fails.append(f"{case}: search box {st['input']}, want a light box")
    # Bubberstation's Show Player Panel asks for color-scheme "light dark": with a dark OS theme Chromium gives light
    # text on a dark canvas. OD's browsers had a transparent background, where Chromium paints no dark canvas: the
    # white panel behind showed, white on white. Text and page background must differ.
    from PIL import Image
    try:
        text = p.js_eval("opts", "getComputedStyle(document.body).color")
        pop = next(x for x in p.popups() if x["name"] == "opts")
        dump = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / slot_name("odprobe") / "framedump"
        p.framedump(3, 3)
        newest = max(dump.glob("*.png"), key=lambda f: f.stat().st_mtime)
    except (ProbeError, StopIteration) as e:
        return fails + [f"{case}: opts popup: {e}"]
    x, y, w, h = (int(float(pop[k])) for k in ("x", "y", "w", "h"))
    im = Image.open(newest).convert("L").crop((x + 4, y + h // 3, x + w - 4, y + h - 4))
    hist = im.histogram()
    bg = max(range(256), key=lambda v: hist[v])  # the most common shade: the page background
    rgb = [int(v) for v in re.findall(r"\d+", text)[:3]]
    lum = (rgb[0] * 299 + rgb[1] * 587 + rgb[2] * 114) // 1000 if len(rgb) == 3 else -1
    print(f"  {case}: opts text {text} (lum {lum}), page background shade {bg}, dark theme {st['dark']}")
    print(f"  {case}: popups " + "; ".join(f"{q['name']} front={q.get('front')} shows={q.get('shows')} "
                                         f"drawn={q.get('drawn')} at {q.get('x')},{q.get('y')}" for q in p.popups()))
    if abs(lum - bg) < 100:
        fails.append(f"{case}: Show Player Panel text {text} on a page of shade {bg}: no contrast")
    return fails + playerpanel_gamepanel(case, p, dump)


def playerpanel_gamepanel(case, p, dump):
    """TG-34 guard: /tg/'s Game Panel (a /datum/browser page with common.css by browse_rsc) in a popup: page #272727,
    title strip #383838, as its CSS says (WebView2 in BYOND 516 draws it so)."""
    from PIL import Image
    want = {"page": (0x27, 0x27, 0x27), "title": (0x38, 0x38, 0x38)}
    got = {}
    try:
        p.command("gamepanel")
        end = time.time() + 8
        while time.time() < end:
            pop = next((x for x in p.popups() if x["name"] == "admin2"), None)
            if pop:
                x, y, w, h = (int(float(pop[k])) for k in ("x", "y", "w", "h"))
                p.framedump(1, 1)
                im = Image.open(max(dump.glob("*.png"), key=lambda f: f.stat().st_mtime)).convert("RGB")
                # Page: low in the page (no text); title strip: its left end (the page is the popup's last 280 px)
                got = {"page": im.getpixel((x + w // 2, y + h - 12)), "title": im.getpixel((x + 4, y + h - 280 + 4))}
                if all(max(abs(a - b) for a, b in zip(got[k], want[k])) <= 3 for k in want):
                    return []
            time.sleep(0.2)
    except ProbeError as e:
        return [f"{case}: game panel: {e}"]
    return [f"{case}: game panel colours {got}, want {want}"]


def run_browsericon(case, golden):
    """LOG-2 (likely T60): scenes/browsericon. A browse() page shows two states of pageonly.dmi by ref URL
    ([0x...]?state=); no atom uses that DMI, so the client has not loaded it. OD asked for it from the CEF thread:
    Timer.Spawn threw (no IoC there) and both images failed. Both must load at 32x32."""
    p = Probe("odprobe")
    odh("scene", case, 400, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    expr = ("['a','b'].map(function(i){var e=document.getElementById(i);"
            "return e?(e.complete?e.naturalWidth+'x'+e.naturalHeight:'loading'):'none'}).join(',')")
    got = ""
    try:
        p.wait_ready()
        end = time.time() + 8
        while time.time() < end:
            try:
                got = p.js_eval("icons", expr)
            except ProbeError:
                got = ""
            if got and "loading" not in got:
                break
            time.sleep(0.2)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: images {got}")
    if got != "32x32,32x32":
        return [f"{case}: icon images {got or 'no answer'}, want 32x32,32x32"]
    return []


def run_keynames(case, golden):
    """The key names the Any macro gives in [[*]] (scenes/tgkeys), as BYOND writes them. BYOND (recorded in
    tgkeys): "Shift", "Ctrl", "`"; the other names from BYOND's key list. OD gave "SHIFT", "CTRL", "NORTH",
    "SPACE": TGMC binds "Ctrl", "Space", "North", so keybinds on these keys (block movement) did nothing."""
    events = HERE.parent / "scenes" / "tgkeys" / "events_od.txt"
    p = Probe("odprobe")
    odh("scene", "tgkeys", 400, 300, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.keys("{SHIFT}{CTRL}{ALT}{UP}{PGUP} {F1}{NUMPAD1}{BACK}{INSERT}A")
        want = ["Shift", "Ctrl", "Alt", "North", "Northeast", "Space", "F1", "Numpad1", "Back", "Insert", "A"]
        deadline = time.time() + 5
        got = []
        while time.time() < deadline:
            text = events.read_text("utf-8", "replace") if events.exists() else ""
            got = re.findall(r"\tdown ([^\t]*)\t", text)
            if len(got) >= len(want):
                break
            time.sleep(0.1)
        if got != want:
            fails.append(f"{case}: KeyDown names {got}, want {want}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_imageloc(case, golden):
    """TGMC shuttle docker landing outline (T26, scenes/imageloc): images in client.images moved by image.loc. OD told
    the client an image's loc only when it went into client.images, so a move was never seen ("walker" stayed on
    one tile, "late" on the turf it was made on) and a removal after a move left the image drawn ("gone")."""
    p = Probe("odprobe")
    odh("scene", case, 320, 320, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        cols, late, gone_last = set(), set(), 0.0
        t0 = time.time()
        while time.time() - t0 < 3.5:
            s = p.screen()
            me = p.find(s, name="viewer")
            if me:
                mx, my = me[0]["x"], me[0]["y"]
                for sp in s["sprites"]:
                    tile = (round((sp["x"] - mx) / 32), round((my - sp["y"]) / 32))
                    if sp.get("name") == "walker":
                        cols.add(tile)
                    elif sp.get("name") == "late":
                        late.add(tile)
                    elif sp.get("name") == "gone":
                        gone_last = time.time() - t0
            time.sleep(0.05)
        if len(cols) < 4 or any(t[1] != 2 for t in cols):
            fails.append(f"{case}: walker drawn on tiles {sorted(cols)}, want many along the row y +2")
        if late != {(3, -2)}:
            fails.append(f"{case}: late drawn on tiles {sorted(late)}, want only (3, -2)")
        if gone_last > 2.0:
            fails.append(f"{case}: gone still drawn {gone_last:.1f} s after start, it left client.images at 0.6 s")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_outlinelag(case, golden):
    """TGMC TAD landing outline on a remote client (T48, scenes/outlinelag): 28 images in client.images follow the
    eye, each moved by image.loc each tick; the server sends with 150 ms latency. Each image change was its own
    reliable message (1100 a second), and only 64 can wait for an ack: the outline fell further behind the eye
    with each step. Each frame the probe gives the eye's x and the images' mean x; the gap must stay within 2
    tiles of the gap at rest."""
    # The 8 s track's reply: 15 s ran out once beside two shards starting their clients
    p = Probe("odprobe", timeout=30)
    odh("scene", case, 352, 352, "--od-only", "--wait", 0, "--cvar", p.cvar,
        "--server-cvar", "net.fakelagmin=0.15")
    try:
        p.wait_ready()
        rows = p.send("track", "ghost", 8000, "img")["rows"]
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    rows = [r for r in rows if r[3] is not None and r[5] >= 20]
    if len(rows) < 100:
        return [f"{case}: {len(rows)} frames with the outline"]
    eyes = [r[1] for r in rows]
    if max(eyes) - min(eyes) < 10:
        return [f"{case}: the eye did not run in the 8 s (x {min(eyes)} to {max(eyes)})"]
    base = rows[0][3] - rows[0][1]
    worst = max(abs(r[3] - r[1] - base) for r in rows)
    print(f"  {case}: {len(rows)} frames, eye x {min(eyes)} to {max(eyes)}, outline off by at most {worst:.1f} tiles")
    if worst > 2:
        return [f"{case}: the outline was {worst:.1f} tiles away from its place by the eye (want 2 or less)"]
    return []


def run_hiddenbrowser(case, golden):
    """TGMC chat autoscroll (T19, scenes/hiddenbrowser): the chat page loads into a browser on a pane that is not
    shown yet, then shows it. tgchat takes as its scroll box the nearest parent with a scrollbar at its first render,
    else window (which never scrolls: no autoscroll). OD's hidden browser was 1x1 px until shown, so a render before
    the show found no scrollbar (a TGMC client: scroll box window, scrollTop 0 after 1000 lines). BYOND lays the
    page out at the control's skin size. At load the page must be wider than 100 px and have its scrollbar."""
    p = Probe("odprobe")
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    got = {}
    try:
        p.wait_ready()
        end = time.time() + 8
        while time.time() < end and len(got) < 2:
            for r in p.send("jsreplies")["replies"]:
                text = str(r)
                for when in ("load", "later"):
                    if when + " " in text:
                        got[when] = text[text.index(when):]
            time.sleep(0.1)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    print(f"  {case}: {got}")
    fails = []
    for when in ("load", "later"):
        m = re.search(r"(\d+)x(\d+) scrollbar=(\w+) min=(\d+)x(\d+)", got.get(when, ""))
        if not m:
            fails.append(f"{case}: no '{when}' report from the page ({got})")
        elif int(m.group(1)) < 100 or m.group(3) != "true":
            fails.append(f"{case}: at {when} the page was {m.group(1)}x{m.group(2)} px, scrollbar {m.group(3)} "
                         "(want its skin width and a scrollbar)")
        elif when == "later" and int(m.group(4)) < 100:
            fails.append(f"{case}: the page was {m.group(4)}x{m.group(5)} px for a time when its pane was shown "
                         "(want no size under 100 px)")
    return fails


def run_imageanim(case, golden):
    """TGMC interact designator (T2, scenes/imageanim): an image animated (a green flash) before it goes into
    client.images. OD gave an image with no entity yet only the end of the animation, so the flash never showed;
    "shown" (animated after it was shown) is the control."""
    p = Probe("odprobe")
    odh("scene", case, 320, 320, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        names = ("flash", "shown", "floorcopy")
        green = dict.fromkeys(names, 0)
        seen = dict.fromkeys(names, 0)
        looks = 0
        t0 = time.time()
        while time.time() - t0 < 4.5:
            looks += 1
            for sp in p.screen()["sprites"]:
                name = sp.get("name")
                if name in seen:
                    seen[name] += 1
                    c = sp.get("color") or [1, 1, 1, 1]
                    if c[0] < 0.6 and c[1] > 0.9:
                        green[name] += 1
            time.sleep(0.03)
        for name in names:
            if not seen[name]:
                fails.append(f"{case}: {name} never drawn")
            elif not green[name]:
                fails.append(f"{case}: {name} drawn in {seen[name]} looks, never green (no flash)")
            elif seen[name] < seen["shown"] * 0.6:
                # All three are in client.images for the same 1 s of each 2 s
                fails.append(f"{case}: {name} drawn in {seen[name]} of {looks} looks, shown in {seen['shown']}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_goonskin(case, golden):
    """GOON-1 (Goonstation: "chat window seems to be going past the game window into the bottom so some text is
    missing"). scenes/goonskin is Goonstation's main window cut down: the right pane is a splitter (rpanewindow,
    DMF 640x499 in a 640x480 pane) with the info over the chat; the info's on-show does winset rpanewindow
    pos=0,30 size=0x0. BYOND (tree of the scene, 516.1): a size of 0 fills to the pane's edge, so the splitter and
    the chat end at the pane's bottom (rpanewindow 30..525 in a 525 pane, chat 147..525). OD ignored a size winset
    on a fully anchored control, so the splitter kept its DMF overflow and its new place: 49 px past the bottom
    (Goonstation at 1600x860: chat to 892, pane to 844). Checked at two window sizes."""
    p = Probe("odprobe")
    odh("scene", case, 900, 600, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        for size in (None, (1200, 800)):
            if size:
                p.send("size", *size)
            rects, end = {}, time.time() + 5
            while time.time() < end:
                rects = {}
                for line in p.send("skinrects")["rects"]:
                    m = re.match(r"(\S+) tree=True vis=True at=(-?\d+),(-?\d+) size=(\d+)x(\d+)", line)
                    if m:
                        rects[m.group(1)] = tuple(int(x) for x in m.groups()[1:])
                # wait for the info's on-show winset (the splitter moves to y 30) and the layout after it
                if "rpane" in rects and "rpane.rpanewindow" in rects and rects["rpane.rpanewindow"][1] - rects["rpane"][1] == 30:
                    break
                time.sleep(0.2)
            what = f"window {size or 'first'}"
            pane, split, chat = rects.get("rpane"), rects.get("rpane.rpanewindow"), rects.get("outputwindow.browseroutput")
            if not (pane and split and chat):
                fails.append(f"{case}: {what}: rpane, rpanewindow or the chat not shown ({sorted(rects)})")
                continue
            bottom = pane[1] + pane[3]
            if split[1] - pane[1] != 30 or abs(split[1] + split[3] - bottom) > 1:
                fails.append(f"{case}: {what}: rpanewindow at y {split[1] - pane[1]} to {split[1] + split[3] - pane[1]} "
                             f"in a pane {pane[3]} high (BYOND: 30 to the pane's bottom)")
            if abs(chat[1] + chat[3] - bottom) > 1:
                fails.append(f"{case}: {what}: the chat ends {chat[1] + chat[3] - bottom} px past the pane's bottom (BYOND 0)")
        # GOON-2: Goonstation's admin verb categories start with a regional indicator (U+1F1E6). BYOND (scene
        # shot byond.png) draws its glyph (Windows takes it from Segoe UI Emoji); OD's tab font had none and drew a
        # missing-glyph box ("?Atom ?Debug"). BYOND puts the tabs in code point order (Status, Commands, then the two
        # admin tabs: Goonstation's prefix is there to put them last); OD sorted by culture, which skips the prefix.
        tabs, end = [], time.time() + 5
        while time.time() < end and sum("Atom" in t or "Debug" in t for t in tabs) < 2:
            tabs = p.send("infotabs")["tabs"]
            time.sleep(0.2)
        for t in tabs:
            title, _, missing = t.partition("\tmissing=")
            if missing:
                fails.append(f"{case}: info tab {title!r}: no glyph for {missing}")
        if sum("Atom" in t or "Debug" in t for t in tabs) < 2:
            fails.append(f"{case}: info tabs {tabs}, want the Atom and Debug verb tabs")
        order = [t.partition("\t")[0] for t in tabs]
        if order != ["Status", "Commands", "\U0001F1E6Atom", "\U0001F1E6Debug"]:
            fails.append(f"{case}: info tab order {order} (BYOND: Status, Commands, then the two admin tabs)")
        # GOON-3: Goonstation's menu item "Use /TG/ style controls" runs "toggle-client-setting tg_controls", a verb
        # with "as anything in" a list. OD's client dropped a command whose argument was not exactly text, num or an
        # atom ("Parsing verb args of type Anything is unimplemented"), also "text|null" and "num|null".
        log = server_log()
        for cmd in ("toggle-client-setting tg_controls", "shot-arg auto", "num-arg 41"):
            p.command(cmd)
        want = ["toggle tg_controls", "text auto", "num 42"]
        got, end = [], time.time() + 3
        while time.time() < end:
            got = re.findall(r"GOON3 (.*)", log.read_text("utf-8", "replace")) if log.exists() else []
            if len(got) >= len(want):
                break
            time.sleep(0.05)
        got = [g.strip() for g in got]
        if got != want:
            fails.append(f"{case}: verb commands with arguments ran as {got}, want {want}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_promptfullscreen(case, golden):
    """UI-45: input() and alert() prompts were OS windows also in fullscreen: each one over the fullscreen game made
    Windows stop presenting it directly (the black flash of UI-38). Now drawn inside the main window while it is
    fullscreen. scenes/promptclose's prompts after is-fullscreen=true (a probe client takes it without changing its
    window): no OS window but the main one while a prompt is open; the prompt has the keys; its answers (double click,
    X / Cancel, OK) work as in a window."""
    prompt_dir = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / slot_name("odprompt")
    results = HERE.parent / "scenes" / "promptclose" / "events_od.txt"
    results.unlink(missing_ok=True)
    p = Probe("odprobe")
    odh("scene", "promptclose", 300, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def wait(fn, timeout):
        end = time.time() + timeout
        while time.time() < end:
            v = fn()
            if v:
                return v
            time.sleep(0.05)
        return None

    def prompt(title):
        return next((q for q in prompts_now() if q.get("title") == title), None)

    def answer(q, action, arg=""):
        (prompt_dir / "answer.txt").write_text(f"{q['id']}\t{action}\t{arg}\n", "utf-8")
        wait(lambda: not (prompt_dir / "answer.txt").exists(), 3)

    def result(n, timeout=2.0):
        def get():
            text = results.read_text("utf-8", "replace") if results.exists() else ""
            m = re.search(rf"^{n} result=(.*)$", text, re.M)
            return m.group(1).strip() if m else None
        return wait(get, timeout)

    def other_os_windows():
        return [w.get("title") for w in p.send("oswindows")["windows"] if w["id"] != 1]

    fails = []
    q = wait(lambda: prompt("P1"), 15)
    if not q:
        return [f"{case}: popup P1 did not open"]
    p.command(".winset mainwindow.is-fullscreen=true")
    time.sleep(0.3)
    answer(q, "close")  # The first prompt opened before fullscreen: an OS window; the next ones come in fullscreen
    steps = [(2, "dblclick", "2", "c"), (3, "close", "", "null"), (4, "close", "", None)]
    for n, action, arg, want in steps:
        q = wait(lambda: prompt(f"P{n}"), 5)
        if not q:
            fails.append(f"{case}: popup P{n} did not open")
            break
        time.sleep(0.3)
        others = other_os_windows()
        keys = p.focus().get("focus")
        print(f"  {case}: P{n} open in fullscreen: other OS windows {others}, focus {keys}")
        if others:
            fails.append(f"{case}: P{n} in fullscreen: other OS windows {others}, want none (in-client)")
        if not str(keys).startswith("Prompt"):
            fails.append(f"{case}: P{n} in fullscreen: keys on {keys}, want the prompt")
        answer(q, action, arg)
        got = result(n, 1.0 if want is None else 2.0)
        if want is None:
            still = wait(lambda: prompt(f"P{n}"), 0.3)
            if got is not None or not still:
                fails.append(f"{case}: P{n}: X with no Cancel gave {got}, open {bool(still)} (want no result, open)")
            answer(prompt(f"P{n}") or q, "submit")
            if result(n) != "b":
                fails.append(f"{case}: P{n}: OK gave {result(n, 0.1)} (want b)")
            continue
        if got != want:
            fails.append(f"{case}: P{n} ({action}): result {got}, want {want}")
    left = wait(lambda: not prompts_now() and not other_os_windows(), 3)
    if not left:
        fails.append(f"{case}: after the answers: prompts {[x.get('title') for x in prompts_now()]}, other OS windows "
                     f"{other_os_windows()}")
    p.command(".winset mainwindow.is-fullscreen=false")
    return fails


def run_promptclose(case, golden):
    """T58 (TGMC: the Spawn verb's popup does not close with its X) and T49 (a double click on a type in the list
    does not pick it). scenes/promptclose opens TGMC's pick_closest_path popups. The X of a popup with Cancel is
    Cancel (a Windows dialog: input() gives null); with no Cancel it does nothing. A double click on a list item is
    OK on that item. OD kept the window on X (its Closing handler refused to close an unanswered prompt), and a
    double click gave the answer but did not close the window. Not recorded on BYOND (its popups take the focus)."""
    prompt_dir = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / slot_name("odprompt")
    results = HERE.parent / "scenes" / case / "events_od.txt"
    results.unlink(missing_ok=True)
    p = Probe("odprobe")
    odh("scene", case, 300, 300, "--od-only", "--wait", 0, "--cvar", p.cvar,
        "--cvar", f"opendream.test_prompt_dir={slot_name('odprompt')}")

    def wait(fn, timeout):
        end = time.time() + timeout
        while time.time() < end:
            v = fn()
            if v:
                return v
            time.sleep(0.05)
        return None

    def prompt(title):
        return next((q for q in prompts_now() if q.get("title") == title), None)

    def answer(q, action, arg=""):
        (prompt_dir / "answer.txt").write_text(f"{q['id']}\t{action}\t{arg}\n", "utf-8")
        wait(lambda: not (prompt_dir / "answer.txt").exists(), 3)

    def result(n, timeout=2.0):
        def get():
            text = results.read_text("utf-8", "replace") if results.exists() else ""
            m = re.search(rf"^{n} result=(.*)$", text, re.M)
            return m.group(1).strip() if m else None
        return wait(get, timeout)

    fails = []
    steps = [(1, "close", "", "null", "X of a list with Cancel"), (2, "dblclick", "2", "c", "double click on c"),
             (3, "close", "", "null", "X of a text with Cancel"), (4, "close", "", None, "X of a list with no Cancel")]
    for n, action, arg, want, what in steps:
        q = wait(lambda: prompt(f"P{n}"), 15 if n == 1 else 5)
        if not q:
            fails.append(f"{case}: step {n}: popup P{n} did not open")
            break
        answer(q, action, arg)
        got = result(n, 1.0 if want is None else 2.0)
        still = wait(lambda: prompt(f"P{n}"), 0.3) and not wait(lambda: not prompt(f"P{n}"), 0.7)
        if want is None:
            if got is not None or not still:
                fails.append(f"{case}: step {n} ({what}): result {got}, popup open {bool(still)} (want: no result, open)")
            answer(prompt(f"P{n}") or q, "submit")
            if result(n) != "b":
                fails.append(f"{case}: step {n}: OK after the X gave {result(n, 0.1)} (want b)")
            continue
        if got != want or still:
            fails.append(f"{case}: step {n} ({what}): result {got}, popup still open {bool(still)} (want {want}, closed)")
        if still:  # go on with the next step
            answer(prompt(f"P{n}") or q, "press", "Cancel")
            result(n)

    # 5: the verb's prompt for its argument (run with no argument), X then a typed answer
    try:
        p.command("Spawn")
        q = wait(lambda: prompt("Spawn"), 5)
        if not q:
            fails.append(f"{case}: step 5: the verb's prompt did not open")
            return fails
        if "Cancel" not in q.get("buttons", []):
            fails.append(f"{case}: step 5: the verb's prompt has buttons {q.get('buttons')} (want OK, Cancel)")
        answer(q, "close")
        still = wait(lambda: prompt("Spawn"), 0.3) and not wait(lambda: not prompt("Spawn"), 0.7)
        got = result(5, 0.5)
        if still or got is not None:
            fails.append(f"{case}: step 5 (X of the verb's prompt): popup still open {bool(still)}, verb ran with {got} "
                         "(want closed, verb not run)")
            if still:
                answer(prompt("Spawn"), "submit")
                result(5)
        results.unlink(missing_ok=True)
        p.command("Spawn")
        q = wait(lambda: prompt("Spawn"), 5)
        if q:
            answer(q, "text", "foo")
            answer(q, "submit")
        if result(5) != "foo":
            fails.append(f"{case}: step 5: the verb's prompt answered foo gave {result(5, 0.1)}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


# scenes/screentext: map pixel boxes (x0, y0, x1, y1, from the top) of the text in each region, from the BYOND
# shot scenes/screentext/byond.png (516.1, 2026-12-06), and the tolerance in pixels for each.
SCREENTEXT_REGIONS = {
    "squad": ((64, 56, 300, 104), (65, 66, 274, 96)), "nuke": ((300, 56, 480, 104), (310, 75, 468, 91)),
    "hive": ((0, 112, 480, 176), (127, 130, 352, 163)), "order": ((0, 208, 480, 280), (88, 233, 389, 259)),
    "A": ((0, 356, 92, 413), (0, 406, 28, 413)), "B": ((100, 356, 188, 413), (100, 356, 119, 364)),
    "C": ((196, 356, 284, 413), (196, 380, 224, 389)), "D": ((292, 356, 380, 413), (292, 406, 327, 413)),
    "E": ((388, 356, 476, 413), (388, 356, 410, 364)), "Q": ((32, 448, 64, 480), (32, 470, 39, 480)),
    "READY": ((96, 448, 128, 480), (99, 472, 124, 479)), "cd": ((160, 448, 192, 480), (165, 457, 191, 469)),
    "EF": ((224, 400, 256, 480), (224, 448, 229, 479)),
}


def screentext_boxes(path):
    """Text boxes per region of a screentext shot, in map pixels (the map found by its floor colour)."""
    from PIL import Image
    im = Image.open(path).convert("RGB")
    px = im.load()
    w, h = im.size
    floor = (0x30, 0x38, 0x40)
    near = lambda c, k, d: max(abs(a - b) for a, b in zip(c[:3], k)) < d  # noqa: E731
    xs = [x for x in range(w) if near(px[x, h // 2], floor, 6)]
    if not xs:
        return None
    ys = [y for y in range(h) if near(px[min(w - 1, xs[0] + 2), y], floor, 6)]
    x0, y0, sx, sy = xs[0], ys[0], (xs[-1] + 1 - xs[0]) / 480, (ys[-1] + 1 - ys[0]) / 480

    def at(mx, my):
        return px[min(w - 1, int(x0 + (mx + 0.5) * sx)), min(h - 1, int(y0 + (my + 0.5) * sy))]
    bg = [floor, at(4, 360), at(40, 70)]  # floor, a green box, the squad picture
    out = {}
    for name, ((rx0, ry0, rx1, ry1), _) in SCREENTEXT_REGIONS.items():
        hit = [(mx, my) for my in range(ry0, ry1) for mx in range(rx0, rx1) if not any(near(at(mx, my), k, 41) for k in bg)]
        out[name] = (min(p[0] for p in hit), min(p[1] for p in hit), max(p[0] for p in hit) + 1,
                     max(p[1] for p in hit) + 1) if hit else None
    return out


def run_screentext(case, golden):
    """T55/T56 (TGMC screen texts and action button maptext; scenes/screentext, BYOND shot byond.png). Where the
    text of each maptext box is. OD read no style= or color= value without quotes (TGMC: style=font-size:20pt;
    text-align:center valign='top'), had no valign (BYOND: none is bottom; valign and align='top' move the text),
    gave a <br> the height of its outer span, and drew <font size = 2> in NotoSans, not the face around it.
    The hive and squad titles are in "F25 Bank", which is not the family name in f25_bank.ttf ("F25 Bank Printer"):
    BYOND draws Arial. OD drew NotoSans (squad and hive boxes up to 40 px off); since T61 Liberation Sans, 2 px."""
    p = Probe("odprobe")
    # client area 480x480: the map at scale 1
    odh("scene", case, 496, 519, "--od-only", "--wait", 0, "--cvar", p.cvar)
    loose = {}
    wrong = {"?": ("no frame", None)}
    try:
        p.wait_ready()
        t0 = time.time()
        while wrong and time.time() - t0 < 8:
            p.framedump(1, 1)
            frames = sorted((p.dir / "framedump").glob("*.png"))
            boxes = screentext_boxes(frames[-1]) if frames else None
            if boxes is None:
                continue
            wrong = {}
            for name, (_, want) in SCREENTEXT_REGIONS.items():
                got = boxes[name]
                tol = loose.get(name, (1, 1, 1, 1) if name == "cd" else (2, 2, 2, 2))
                if got is None or any(abs(g - w_) > t for g, w_, t in zip(got, want, tol)):
                    wrong[name] = (got, want)
            time.sleep(0.2)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return [f"{case}: {name} text at {got}, BYOND {want}" for name, (got, want) in wrong.items()]
# name: (left, right, top, bottom) in map pixels
FONTFACE_ROWS = {"mission": (0, 480, 0, 64), "plain": (0, 480, 64, 96), "missing": (0, 480, 96, 128),
                 "arial": (0, 480, 128, 160), "small": (0, 480, 160, 192)}
FONTFACE_ROWS.update({f"col{i}": (i * 80, i * 80 + 80, 192, 288) for i in range(6)})


def fontface_measure(path, zoom):
    """Per row of scenes/fontface: the box of the bright (text) pixels and the runs of rows with bright pixels (the
    lines), in map pixels; and the count of edge pixels (not floor, not bright). The map is found by its floor."""
    from PIL import Image
    im = Image.open(path).convert("RGB")
    px = im.load()
    w, h = im.size
    floor = (0x30, 0x38, 0x40)
    near = lambda c: max(abs(a - b) for a, b in zip(c, floor)) < 6  # noqa: E731
    xs = [x for x in range(w) if near(px[x, h // 2])]
    if not xs:
        return None
    ys = [y for y in range(h) if near(px[xs[0], y])]
    x0, y0 = xs[0], ys[0]
    if xs[-1] + 1 - x0 < 480 * zoom or ys[-1] + 1 - y0 < 288 * zoom - 4:
        return None
    out = {}
    for name, (left, right, ra, rb) in FONTFACE_ROWS.items():
        lit, edge = [], 0
        for my in range(ra * zoom, rb * zoom):
            row = []
            for mx in range(left * zoom, right * zoom):
                c = px[x0 + mx, y0 + my]
                if sum(c) > 480:
                    row.append(mx)
                elif not near(c) and sum(c) > 240:
                    edge += 1
            lit.append(row)
        rows = [i for i, r in enumerate(lit) if r]
        if not rows:
            out[name] = None
            continue
        runs = []
        for i in rows:
            if runs and i == runs[-1][1]:
                runs[-1][1] = i + 1
            else:
                runs.append([i, i + 1])
        allx = [x for r in lit for x in r]
        out[name] = {"box": tuple(v / zoom for v in (min(allx), rows[0] + ra * zoom, max(allx) + 1, rows[-1] + 1 + ra * zoom)),
                     "lines": [((a + ra * zoom) / zoom, (b + ra * zoom) / zoom) for a, b in runs], "edge": edge / zoom / zoom,
                     # rows of an underline: lit across most of a long text
                     "rule": sum(1 for r in lit if len(r) > max(0.8 * (max(allx) - min(allx)), 60 * zoom)) / zoom}
    return out


def fontface_diff(got, want, tol):
    """What differs by more than tol map pixels between two fontface_measure results."""
    if got is None:
        return ["no map in the frame"]
    bad = []
    for name, w_ in want.items():
        g = got.get(name)
        if g is None or w_ is None:
            if g != w_:
                bad.append(f"{name}: {g and g['box']} BYOND {w_ and w_['box']}")
            continue
        lines_ok = len(g["lines"]) == len(w_["lines"]) and all(
            abs(a - c) <= tol and abs(b - d) <= tol for (a, b), (c, d) in zip(g["lines"], w_["lines"]))
        if any(abs(a - b) > tol for a, b in zip(g["box"], w_["box"])) or not lines_ok:
            bad.append(f"{name}: box {g['box']} lines {g['lines']}; BYOND box {w_['box']} lines {w_['lines']}")
        if g["rule"] != w_["rule"]:
            bad.append(f"{name}: underline {g['rule']} px thick, BYOND {w_['rule']}")
    return bad


def mapzoom_metrics(path):
    """Red tile box (eye tile, 32 px icon) and the grey map's run on the row above it, in frame pixels; lines: the
    median width of the white floor lines on that row (pixels over 135)."""
    from PIL import Image
    im = Image.open(path).convert("RGB")
    px = im.load()
    w, h = im.size
    red = [(x, y) for y in range(h) for x in range(w) if px[x, y][0] > 200 and px[x, y][1] < 60]
    if not red:
        raise ValueError(f"{path.name}: no red tile")
    x0, x1 = min(p[0] for p in red), max(p[0] for p in red)
    y0, y1 = min(p[1] for p in red), max(p[1] for p in red)
    row = [px[x, max(y0 - 3, 0)][0] for x in range(w)]
    on = [x for x in range(w) if row[x] > 40]
    runs, cur = [], 0
    for v in row:
        if v > 135:
            cur += 1
        elif cur:
            runs.append(cur)
            cur = 0
    return {"red": x1 - x0 + 1, "red_cx": (x0 + x1) / 2, "red_cy": (y0 + y1) / 2,
            "map": (min(on), max(on)) if on else None, "lines": sorted(runs)[len(runs) // 2] if runs else 0}


def run_mapzoom(case, golden):
    """MISC-5 (map zoom set by winset or the .dmf took no effect on the main map: TGMC's pixel size and scaling
    preferences, winset(mapwindow.map, "zoom=..."), did nothing). scenes/mapzoom: a 7x7 tile view (224 px) with a
    red eye tile. BYOND shots (map only, 384 px map control): zoom=1 a 224 px map centred, red 32 px; zoom=2 red 64
    px, the map fills the control and is cut; icon-size=16 red 16 px, map 112; letterbox=false at zoom 0 fills the
    width (red 54 px) and cuts the height; zoom=1.5 with zoom-mode=blur red 48 px, map 336, each 1 px line spread
    over 3 px (bilinear from the map's own size). OD drew the fitted map each time.
    "dmf": the skin's icon-size = 32 before any winset (BYOND by_dmf.png: as zoom=1). e399737b read it when the skin
    loaded, before the world's icon size came (0): zoom infinity, a black map (scene mobdraw)."""
    p = Probe("odprobe")
    odh("scene", case, 400, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    dump_dir = p.dir / "framedump"
    shots = {}
    try:
        p.wait_ready()
        cw, ch = (int(v) for v in p.winget("map", "size").split("x"))
        for name, params in (("dmf", None), ("fit", "icon-size=0"), ("zoom1", "zoom=1"), ("zoom2", "zoom=2"),
                             ("icon16", "zoom=0;icon-size=16"), ("nolb", "icon-size=0;letterbox=false"),
                             ("blur", "letterbox=true;zoom=1.5;zoom-mode=blur")):
            if params:
                p.command('.winset "' + ";".join("map." + x for x in params.split(";")) + '"')
            for f in dump_dir.glob("*.png"):
                f.unlink()
            p.framedump(2, 2)
            frames = sorted(dump_dir.glob("*.png"))
            if not frames:
                return [f"{case}: {name}: no frame filmed"]
            shots[name] = mapzoom_metrics(frames[-1])
    except (ProbeError, ValueError) as e:
        return [f"{case}: {e}"]
    print(f"  {case}: control {cw}x{ch} {shots}")
    fit = shots["fit"]
    cx, cy = fit["red_cx"], fit["red_cy"]
    fails = []
    want = {"dmf": (32, 224), "zoom1": (32, 224), "zoom2": (64, None), "icon16": (16, 112),
            "nolb": (32 * max(cw, ch) / 224, None), "blur": (48, 336)}
    for name, (red, width) in want.items():
        m = shots[name]
        got_w = m["map"][1] - m["map"][0] + 1 if m["map"] else 0
        if abs(m["red"] - red) > 1.5:
            fails.append(f"{case}: {name}: red tile {m['red']} px wide, BYOND {red:.0f}")
        if width is None:
            if got_w < cw - 2:
                fails.append(f"{case}: {name}: map {got_w} px wide, BYOND fills the control ({cw})")
        elif abs(got_w - width) > 2:
            fails.append(f"{case}: {name}: map {got_w} px wide, BYOND {width}")
        if abs(m["red_cx"] - cx) > 1.5 or abs(m["red_cy"] - cy) > 1.5:
            fails.append(f"{case}: {name}: red tile centre {m['red_cx']},{m['red_cy']}, not centred as at zoom 0 "
                         f"({cx},{cy})")
    if shots["blur"]["lines"] < 3:
        fails.append(f"{case}: blur: lines {shots['blur']['lines']} px wide, BYOND 3 (bilinear)")
    return fails


def run_playonce(case, golden):
    """MISC-10 (the first frame of a play-once icon animation showed one tick, 0.1 s, less than on BYOND).
    scenes/playonce, world.fps 10: each 1.5 s "a" gets icon_state once1 (6 frames of 0.1 s, loop 1), "b" once2 (0.2 s
    frames), "d" a flick of once2. BYOND films (map only, 9 starts, window shots 15-20 ms apart): first frame (black)
    of once1 67-108 ms, once2 158-198 ms, flick 158-220 ms. OD: once1 0 ms (not drawn), once2 77-101 ms; flick
    197-203 ms (right)."""
    from PIL import Image
    p = Probe("odprobe")
    odh("scene", case, 300, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    names = {"K": (0, 0, 0), "R": (255, 0, 0), "G": (0, 255, 0), "B": (0, 0, 255), "Y": (255, 255, 0),
             "W": (255, 255, 255), "-": (128, 128, 128)}
    try:
        p.wait_ready()
        # One cycle is 1.5 s: 2.1 s of frames hold a whole start with the floor before it
        old, p.timeout = p.timeout, 15
        p.send("framedump", 300, 60)
        p.timeout = old
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted((p.dir / "framedump").glob("*.png"))
    if not frames:
        return [f"{case}: no frame filmed"]
    w, h = Image.open(frames[0]).size
    s = min(w, h) / 3
    pts = {"a": (w / 2 - s, h / 2), "b": (w / 2 + s, h / 2), "d": (w / 2, h / 2 - s)}
    seq = {k: [] for k in pts}
    for f in frames:
        ms = int(f.stem.split("_")[1])
        im = Image.open(f).convert("RGB")
        for k, (x, y) in pts.items():
            c = im.getpixel((int(x), int(y)))
            n = min(names, key=lambda m: sum((a - b) ** 2 for a, b in zip(names[m], c)))
            if not seq[k] or seq[k][-1][1] != n:
                seq[k].append((ms, n))
    first = {}
    for k, runs in seq.items():
        # From the floor ("-") to the first colour of the start, then to red
        for i in range(1, len(runs) - 1):
            if runs[i - 1][1] == "-" and runs[i][1] in "KR":
                red = next((ms for ms, n in runs[i:] if n == "R"), None)
                if red is not None:
                    first[k] = red - runs[i][0]
                    break
    print(f"  {case}: first frame ms {first}  runs " + "; ".join(
        f"{k} " + " ".join(n for _, n in v) for k, v in seq.items()))
    fails = []
    for k, (lo, hi) in {"a": (60, 140), "b": (160, 240), "d": (160, 240)}.items():
        if first.get(k) is None or not lo <= first[k] <= hi:
            fails.append(f"{case}: {k}: first frame {first.get(k)} ms, BYOND {lo}-{hi}")
    return fails


def run_fontface(case, golden):
    """T61 (TGMC mission start message: other face, wider, second line lower than BYOND; scenes/fontface, BYOND shots
    by1.png at zoom 1 and by2.png at zoom 2). TGMC asks for font-family "F25 Bank"; f25_bank.ttf names itself
    "F25 Bank Printer", so BYOND finds no face of that name and draws Arial. Maptext with no font at all is Arial 10pt
    on BYOND too. OD drew both in NotoSans (no font: 8pt). Each row: the box of the text and the top and bottom of
    each line, in map pixels, at zoom 1 and zoom 2 (BYOND doubles the zoom 1 text there); the underline's thickness.
    Line spacing (columns): BYOND puts the first baseline an ascent below the top, and line-height m makes lines
    m * ascent apart (Grand9K Pixel 6pt with 1.0: 10 px, TGMC runechat; OD had 12, the normal spacing)."""
    p = Probe("odprobe")
    scene = HERE.parent / "scenes" / case
    want = {1: fontface_measure(scene / "by1.png", 1), 2: fontface_measure(scene / "by2.png", 2)}
    # Client area 480x288 holds the map at zoom 1 (the skin's), 960x576 at zoom 2
    odh("scene", case, 496, 327, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        for zoom in (1, 2):
            if zoom == 2:
                p.send("size", 960, 576)
                p.command('.winset "map.zoom=2"')
            t0, bad = time.time(), ["no frame"]
            while bad and time.time() - t0 < 6:
                p.framedump(1, 1)
                frames = sorted((p.dir / "framedump").glob("*.png"))
                got = fontface_measure(frames[-1], zoom) if frames else None
                bad = fontface_diff(got, want[zoom], 2 if zoom == 1 else 1.5)
            if got:
                print(f"  {case}: zoom {zoom}: edge pixels OD/BYOND " +
                      ", ".join(f"{k} {got[k]['edge']:.0f}/{v['edge']:.0f}" for k, v in want[zoom].items() if v and got.get(k)))
            fails += [f"{case}: zoom {zoom}: {b}" for b in bad]
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


BOLDTEXT_ROWS = ["plain", "b", "i", "bi", "wstyle", "wclass", "istyle", "iclass", "s"]
BOLDTEXT_FACES = ["default", "arial", "grand9k", "pixellari"]


def boldtext_measure(path):
    """Per cell of scenes/boldtext (4 columns of 120 px, 9 rows of 32 px, a 64 px wrap row): box and line runs of the
    bright pixels, ink (sum of the light over the floor), slant (leftmost bright pixel of the first glyph per row,
    least squares, + is top to the right), rows of a strike (bright across most of the text). Map pixels."""
    from PIL import Image
    im = Image.open(path).convert("RGB")
    px = im.load()
    w, h = im.size
    floor = (0x30, 0x38, 0x40)
    near = lambda c: max(abs(a - b) for a, b in zip(c, floor)) < 6  # noqa: E731
    xs = [x for x in range(w) if near(px[x, h // 2])]
    if not xs:
        return None
    ys = [y for y in range(h) if near(px[xs[0], y])]
    x0, y0 = xs[0], ys[0]
    if xs[-1] + 1 - x0 < 480 or ys[-1] + 1 - y0 < 348:
        return None
    fs = sum(floor)
    out = {}
    for c, face in enumerate(BOLDTEXT_FACES):
        cells = [(r, i * 32, i * 32 + 32) for i, r in enumerate(BOLDTEXT_ROWS)] + [("wrap", 288, 352)]
        for name, ya, yb in cells:
            lit, ink = [], 0.0
            for my in range(ya, yb):
                row = []
                for mx in range(c * 120, c * 120 + 120):
                    p = px[x0 + mx, y0 + my]
                    v = (sum(p) - fs) / (765 - fs)
                    if v > 0.05:
                        ink += min(v, 1)
                    if sum(p) > 480:
                        row.append(mx - c * 120)
                lit.append(row)
            rows = [i for i, r in enumerate(lit) if r]
            if not rows:
                out[(face, name)] = None
                continue
            runs = []
            for i in rows:
                if runs and i == runs[-1][1]:
                    runs[-1][1] = i + 1
                else:
                    runs.append([i, i + 1])
            allx = [x for r in lit for x in r]
            left = [(y, min(lit[y])) for y in range(*runs[0]) if lit[y]]
            lo = min(x for _, x in left)
            pts = [(y, x) for y, x in left if x <= lo + 6]
            my_, mx_ = sum(y for y, _ in pts) / len(pts), sum(x for _, x in pts) / len(pts)
            den = sum((y - my_) ** 2 for y, _ in pts)
            span = max(allx) - min(allx)
            out[(face, name)] = {
                "box": (min(allx), rows[0] + ya, max(allx) + 1, rows[-1] + 1 + ya),
                "lines": [(a + ya, b + ya) for a, b in runs], "ink": ink,
                "slant": -sum((y - my_) * (x - mx_) for y, x in pts) / den if den else 0.0,
                "rule": [i + ya for i, r in enumerate(lit) if len(r) > 0.8 * span]}
    return out


def boldtext_diff(got, want):
    """What differs from BYOND: box or lines by more than 2 px, slant by more than 0.12, ink against the plain cell of
    the same face by more than 15 %, strike rows by more than 1 px. The wrap row: only the box's x (BYOND puts
    Pixellari lines 14 px apart, OD 16: a gap of normal line spacing, not of bold). The face with no font: BYOND
    draws Arial 10pt with no antialias, with other advances (T61; plain 3 px narrower, bold italic 9 px wider than
    Liberation Sans), so only the line count, italic slanted and bold heavier (ink 1.25)."""
    if got is None:
        return ["no map in the frame"]
    bad = []
    for (face, name), w_ in want.items():
        g = got.get((face, name))
        if g is None or w_ is None:
            if (g is None) != (w_ is None):
                bad.append(f"{face} {name}: {g and g['box']} BYOND {w_ and w_['box']}")
            continue
        where = f"{face} {name}"
        aliased = face == "default"
        tol = 99 if aliased else 2
        if name == "wrap":
            if abs(g["box"][0] - w_["box"][0]) > tol or abs(g["box"][2] - w_["box"][2]) > tol:
                bad.append(f"{where}: box x {g['box'][0]}-{g['box'][2]}, BYOND {w_['box'][0]}-{w_['box'][2]}")
            continue
        lines_ok = len(g["lines"]) == len(w_["lines"]) and all(
            abs(a - c) <= tol and abs(b - d) <= tol for (a, b), (c, d) in zip(g["lines"], w_["lines"]))
        if any(abs(a - b) > tol for a, b in zip(g["box"], w_["box"])) or not lines_ok:
            bad.append(f"{where}: box {g['box']} lines {g['lines']}; BYOND {w_['box']} {w_['lines']}")
        slanted = w_["slant"] > 0.1
        if (aliased and slanted != (g["slant"] > 0.1)) or (not aliased and abs(g["slant"] - w_["slant"]) > 0.12):
            bad.append(f"{where}: slant {g['slant']:.2f}, BYOND {w_['slant']:.2f}")
        gp, wp = got.get((face, "plain")), want.get((face, "plain"))
        if gp and wp and name != "plain":
            gr, wr = g["ink"] / gp["ink"], w_["ink"] / wp["ink"]
            if (aliased and (gr > 1.25) != (wr > 1.25)) or (not aliased and abs(gr / wr - 1) > 0.15):
                bad.append(f"{where}: ink {gr:.2f} of plain, BYOND {wr:.2f}")
        if len(g["rule"]) != len(w_["rule"]) or any(abs(a - b) > 1 for a, b in zip(g["rule"], w_["rule"])):
            bad.append(f"{where}: strike rows {g['rule']}, BYOND {w_['rule']}")
    return bad


def run_boldtext(case, golden):
    """MISC-37 (maptext had no bold, italic or strike: <b>, <i>, <s>, font-weight, font-style by style and by class
    were dropped). scenes/boldtext, BYOND shot by1.png: four faces (no font: Arial 10pt; a missing face 12pt: Arial,
    which has real Bold and Italic faces; Grand9K Pixel 6pt and Pixellari 12pt, game fonts with no bold or italic
    file: GDI makes them, bold 1 px wider a glyph, italic sheared 1/3). Each cell: text box and lines, slant, ink
    against plain, strike rows; and a bold line that wraps in the 120 px box."""
    p = Probe("odprobe")
    want = boldtext_measure(HERE.parent / "scenes" / case / "by1.png")
    odh("scene", case, 496, 391, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        t0, bad = time.time(), ["no frame"]
        while bad and time.time() - t0 < 6:
            p.framedump(1, 1)
            frames = sorted((p.dir / "framedump").glob("*.png"))
            bad = boldtext_diff(boldtext_measure(frames[-1]) if frames else None, want)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return [f"{case}: {b}" for b in bad]


def run_slowball(case, golden):
    """T43 (TGMC: the TE tesla shock rifle's ball is very stuttery; scenes/slowball). Each 0.4 s the ball moves a
    tile, sets pixel_x back by the tile and animates it 4.5 ds (ANIMATION_END_NOW) while the last glide still runs.
    The client put the old glide's end over the new start look: after the first tile the ball stood still and jumped
    32 px at each move. Probe "track bullet MS xy" gives the drawn place each frame; at a move the ball may jump
    the last 10% of a glide (3.6 px).
    MISC-18: the ball also stepped back 1 px now and then. A client tick with no game state moved the game clock
    (CurTime) on, and the late state then set it back. The server sends with up to 20 ms of random lag
    (net.fakelagrand), as over a real network: with the old clock most 1.5 s films had a back step. The probe gives
    CurTime each frame: it must not go back, at client.fps 60 (scene), 0 (world.fps 20), 40 and 300 (no cap).
    Old clock: 20 of 20 runs failed. A step back after a stall of states (over 100 ms) is taken on purpose.
    MISC-19: under the lag the ball jumped a tile now and then: the animate() event came before the message with its
    start look, and the client started the step from the end look (nothing to animate)."""
    p = Probe("odprobe")
    odh("scene", case, 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar, "--server-cvar", "net.fakelagrand=0.02")
    p.set_cvar("display.vsync", "false")  # a 60 Hz monitor would be the cap at fps 300
    fails = []
    # (client.fps, ms filmed, map frames a second: least, most)
    for fps, ms, (lo, hi) in ((60, 3500, (50, 70)), (0, 1500, (16, 24)), (40, 1500, (33, 47)), (300, 1500, (100, 1e9))):
        try:
            if fps == 60:
                p.wait_ready()
            else:
                p.command(f"set-fps {fps}")
            old = p.timeout
            p.timeout = 15
            reply = p.send("track", "bullet", ms, "xy")
            p.timeout = old
        except ProbeError as e:
            return fails + [f"{case}: probe: {e}"]
        rows, times = reply["rows"], reply["times"]
        # A step back of more than two ticks (100 ms) comes after a stall of states (the lag can drop one): the
        # client takes it on purpose, and the ball's step with it is not counted
        stall = {i + 1 for i, (a, b) in enumerate(zip(times, times[1:])) if a[0] - b[0] > 100}
        back = [round(b[0] - a[0], 1) for a, b in zip(times, times[1:]) if 0 < a[0] - b[0] <= 100]
        paths = {}
        for i, row in enumerate(rows):
            for nid, wx, wy, px, py in row[1:]:
                paths.setdefault(nid, []).append((i, wx * 32 + px))
        # (pixels moved, row, game time passed): the glide is 0.07 px a ms; a slow frame (the cap change) moves more
        steps = [(b[1] - a[1], b[0], times[b[0]][0] - times[a[0]][0]) for path in paths.values()
                 for a, b in zip(path, path[1:])]
        if len(steps) < ms / 1000 * 20:
            fails.append(f"{case}: fps {fps}: the ball drawn in {len(steps)} frames")
            continue
        # MISC-19: under lag the animate() event came before its start look, the step animated nothing and the ball
        # jumped a tile (8 of 19 runs). One such jump fails.
        jumps = [round(d) for d, i, dt in steps if (d < -0.5 or d > 6 + 0.1 * dt) and i not in stall]
        moving = sum(1 for d, i, dt in steps if d > 0)
        # Drawn rate over the last second: the new cap is on by then
        last = [(r[0], t[1]) for r, t in zip(rows, times) if r[0] >= rows[-1][0] - 1000]
        rate = (last[-1][1] - last[0][1]) / max(0.001, (last[-1][0] - last[0][0]) / 1000)
        print(f"  {case}: fps {fps}: {len(steps)} frames, {moving} moved, jumps {jumps[:10]}, "
              f"time back {back[:5]}, {rate:.0f} map frames/s" + (f", stalls {len(stall)}" if stall else ""))
        if jumps:
            fails.append(f"{case}: fps {fps}: {len(jumps)} jumps of more than 6 px or back: {jumps[:10]}")
        if back:
            fails.append(f"{case}: fps {fps}: game time went back {len(back)} times (ms): {back[:5]}")
        # A short film can hold the new ball's 0.4 s wait before its first move: only the long one counts
        if fps == 60 and moving < len(steps) * 0.25:
            fails.append(f"{case}: fps {fps}: the ball moved in {moving} of {len(steps)} frames")
        if not lo <= rate <= hi:
            fails.append(f"{case}: fps {fps}: {rate:.0f} map frames a second, want {lo}-{hi}")
    return fails


def mobdraw_pillar(path):
    """scenes/mobdraw frame: the pixels of the Behemoth's blue tail and of the pillar's yellow in a box at the middle
    of the window (the eye follows the Behemoth; the lying human at (11,2) stays out of the box)"""
    from PIL import Image
    im = Image.open(path).convert("RGB")
    w, h = im.size
    box = im.crop((w // 2 - 60, h // 2 - 50, w // 2 + 40, h // 2 + 30))
    tail, pillar = set(), set()
    for i, (r, g, b) in enumerate(box.get_flattened_data()):
        at = (i % box.width, i // box.width)
        if b > r + 40 and b > 90:
            tail.add(at)
        elif r > 200 and g > 150 and b < 90 and r - g < 90:
            pillar.add(at)
    if not tail or not pillar:
        return None
    return frozenset(tail), frozenset(pillar)


def run_mobdraw(case, golden):
    """T73 (TGMC: the Behemoth's carried pillar stutters while it moves; scenes/mobdraw). The pillar follows its
    holder with loc = in the holder's Moved(), with the same glide_size; the eye is the Behemoth. Both glide the
    same (probe track), but the client drew each sprite at a part of a pixel (the map corner is on whole pixels):
    the pillar (turned, sampled bilinear) and the Behemoth (keep-together) were rounded each in their own way, and
    the pillar moved against the Behemoth by up to 1.3 px from frame to frame. BYOND glides on whole pixels. Verb
    stroll walks 4 tiles east; in the frames of one dir the pillar must keep its place on the Behemoth.
    The scene also holds T64 (fireman carry, the game's steps from grab to carry): BYOND 516 shot and OD the same
    to the pixel (not a check here; see the issue file)."""
    p = Probe("odprobe")
    odh("scene", case, 700, 470, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.command("stroll")
        p.framedump(150, 150)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted(dump_dir.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    rows = [m for m in map(mobdraw_pillar, frames) if m]
    if len(rows) < 10:
        return [f"{case}: Behemoth and pillar found in {len(rows)} of {len(frames)} frames"]
    # The frames of one look of the Behemoth (its tail pixels by the pixel count: one dir); the eye follows it, so
    # its pixels and the pillar's must stay the same in each frame of that look
    counts = {}
    for tail, _ in rows:
        counts[len(tail)] = counts.get(len(tail), 0) + 1
    n_main = max(counts, key=counts.get)
    main = [(tail, pillar) for tail, pillar in rows if len(tail) == n_main]
    tails = {tail for tail, _ in main}
    pillars = {pillar for _, pillar in main}
    print(f"  {case}: {len(frames)} frames, {len(main)} of one look: {len(tails)} different Behemoth pictures, "
          f"{len(pillars)} different pillar pictures")
    fails = []
    if len(main) < 20:
        fails.append(f"{case}: only {len(main)} frames of one look")
    if len(pillars) > 1:
        fails.append(f"{case}: T73 the pillar moved on the Behemoth: {len(pillars)} pictures in {len(main)} frames (BYOND: 1)")
    if len(tails) > 1:
        fails.append(f"{case}: T73 the Behemoth (the eye) moved on the screen: {len(tails)} pictures (BYOND: 1)")
    return fails


def run_kingbeam(case, golden):
    """T54 guard (TGMC King's Zero-Form beam charge fade-in; scenes/kingbeam, measure.py). The beam type animates
    alpha 0 to 255 over 2 s in New(), then the game sets alpha = 255 at once; its look is a nullspace object that
    fades the same way, in each segment's vis_contents. BYOND film: the set alpha does not stop the fade, the
    vis_contents object fades too, and row 1 (both) is the product of both. Verb fire draws the three rows. The
    client films about 0.3 s, then one frame after the fade. Levels of the last early frame (at most 0.4 s after
    the first beam frame) as a part of the end level: BYOND at 0.3 s row 1 about 0.02, rows 2 and 3 about 0.15.
    Passed on main when written (no OD fault found for T54)."""
    kb_measure = scene_module("kingbeam", "measure")
    from PIL import Image
    p = Probe("odprobe")
    odh("scene", case, 496, 340, "--od-only", "--wait", 0, "--cvar", p.cvar)
    dump_dir = p.dir / "framedump"
    early_dir = p.dir / "framedump_early"
    early_dir.mkdir(exist_ok=True)
    try:
        p.wait_ready()
        for d in (dump_dir, early_dir):
            for f in d.glob("*.png"):
                f.unlink()
        p.command("fire")
        p.framedump(50, 50)
        for f in dump_dir.glob("*.png"):
            f.rename(early_dir / f.name)
        time.sleep(2.2)  # the 2 s fade ends: no state to wait on, the client runs it by its own clock
        p.framedump(1, 1)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    end_frames = list(dump_dir.glob("*.png"))
    if not end_frames:
        return [f"{case}: no end frame"]
    end_im = Image.open(end_frames[0]).convert("RGB")
    rows = kb_measure.rows_of(end_im)
    if len(rows) < 3:
        return [f"{case}: beam rows not found at the end ({rows})"]
    end = kb_measure.levels(end_im, rows)
    early = [(kb_measure.frame_ms(f), kb_measure.levels(Image.open(f).convert("RGB"), rows))
             for f in sorted(early_dir.glob("*.png"), key=kb_measure.frame_ms)]
    lit = [(ms, lv) for ms, lv in early if max(lv) > 1]
    if not lit or min(end) < 150:
        return [f"{case}: no beam in the first {len(early)} frames, or end levels low {end}"]
    at = [lv for ms, lv in lit if ms <= lit[0][0] + 400][-1]
    part = [round(a / e, 2) for a, e in zip(at, end)]
    print(f"  {case}: {len(early)} early frames, rows {rows}, levels at most 0.4 s in / end: {part}, end {[round(e) for e in end]}")
    fails = []
    for name, v, hi in (("game path", part[0], 0.25), ("segments alone", part[1], 0.5), ("visuals alone", part[2], 0.5)):
        if v > hi:
            fails.append(f"{case}: T54 {name}: {v} of the end level early, want at most {hi} (a 2 s fade-in)")
    return fails


def run_mirage(case, golden):
    """T50 (TGMC Hunter's Mirage: each illusion and the Hunter drawn as a jumble of all of them; scenes/mirage,
    BYOND shot scenes/mirage/byond.png). A carbon mob has render_target = ref(src) (drawn, no "*"); the illusions
    copy its appearance each second, so all have that name. OD drew all into one texture and each showed all four
    dirs' halves. BYOND: each atom as itself; a render_source of the name shows the Hunter (the oldest). Checks the
    colour halves in each tile after the illusions' first copy. T80 (Hunter pounce after-images all face south):
    an obj given a /mutable_appearance takes its dir on BYOND; OD kept the obj's dir. Row 2: one per mob."""
    p = Probe("odprobe")
    odh("scene", case, 304, 220, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    try:
        p.wait_ready()
        # PERF-16: the sprite cache keeps the drawn render targets too; each kept list against one made again
        p.set_cvar("opendream.sprite_cache", "true")
        p.send("spritecache", "verify", "on")
        t0 = time.time()
        while time.time() - t0 < 8 and log.read_text("utf-8", "replace").count("COPIED") < 3:
            time.sleep(0.05)
        if log.read_text("utf-8", "replace").count("COPIED 1") < 3:
            return [f"{case}: the illusions did not copy the Hunter's render_target (log)"]
        dump_dir = p.dir / "framedump"
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(3, 3)
        cache = p.send("status")
        verify = p.send("spritecache", "verify", "get")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    frames = sorted(dump_dir.glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    if not frames:
        return [f"{case}: no frames"]
    from PIL import Image
    im = Image.open(frames[-1]).convert("RGB")
    px = im.load()
    floor = [(x, y) for y in range(im.height) for x in range(im.width) if px[x, y] == (40, 40, 40)]
    if not floor:
        return [f"{case}: no map found"]
    left, top = min(x for x, _ in floor), min(y for _, y in floor)
    colours = {"red": (255, 0, 0), "green": (0, 255, 0), "blue": (0, 0, 255), "yellow": (255, 255, 0)}
    want = {(2, 4): "red", (4, 4): "yellow", (6, 4): "blue", (8, 4): "green", (5, 2): "red"}
    # T80: after-images (obj.appearance = a mutable appearance with the owner's dir) 2 tiles below each mob
    want.update({(2, 2): "red", (4, 2): "yellow", (6, 2): "blue", (8, 2): "green"})
    fails, seen = [], {}
    for (tx, ty), own in want.items():
        x0, y0 = left + (tx - 1) * 32, top + (5 - ty) * 32
        counts = {n: 0 for n in colours}
        for y in range(y0, y0 + 32):
            for x in range(x0, x0 + 32):
                for n, c in colours.items():
                    if px[x, y] == c:
                        counts[n] += 1
        seen[(tx, ty)] = {n: v for n, v in counts.items() if v}
        others = sum(v for n, v in counts.items() if n != own)
        if counts[own] < 400 or others > 32:
            fails.append(f"{case}: {'T80' if ty == 2 and tx != 5 else 'T50'} tile {tx},{ty}: {seen[(tx, ty)]}, "
                         f"want {own} half only (512 px)")
    kept = cache.get("sprite_cache_drawn_targets", 0)
    print(f"  {case}: {seen}; drawn targets from the sprite cache {kept}, verify {verify.get('compared')} compared, "
          f"{verify.get('mismatches')} mismatches")
    if not kept:
        fails.append(f"{case}: no drawn render target came from the sprite cache (PERF-16: they were never kept)")
    if verify.get("mismatches"):
        fails.append(f"{case}: sprite cache verify: {verify.get('mismatches')} mismatches, last {verify.get('last')}")
    return fails


def run_radialanim(case, golden):
    """T20 (TGMC: radial choices blank until the mouse goes over one; scenes/radialanim). A new slice is animated
    (scale 0.1 to 1), then gets its choice icon as an overlay, in one tick. The client put the animation's start
    look (the look at the animate() call, no overlay) over the newer look of the state, so the choice was lost
    until the next change of look (the hover's icon_state). Each look: slices drawn (white) and choices (blue).
    Also a TGMC projectile (T42): made invisible, animated, then invisibility 0 in one tick; it was not drawn."""
    p = Probe("odprobe")
    odh("scene", case, 320, 320, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        looks = short = bullets = 0
        worst = None
        t0 = time.time()
        while time.time() - t0 < 4.5:
            sp = p.screen()["sprites"]
            bullets += any(x.get("name") == "bullet" for x in sp)
            slices = [x for x in sp if x.get("layer") == 10 and (x.get("alpha") or 0) > 0]
            choices = [x for x in sp if x.get("layer") == 11]
            if slices:
                looks += 1
                if len(choices) < len(slices) or len(slices) < 3:
                    short += 1
                    worst = (len(slices), len(choices))
            time.sleep(0.05)
        if not looks:
            fails.append(f"{case}: no slice drawn")
        elif short > looks * 0.2:
            fails.append(f"{case}: {short} of {looks} looks drew fewer choices than slices (last {worst[1]} of {worst[0]})")
        if bullets < looks * 0.6:
            fails.append(f"{case}: the bullet drawn in {bullets} of {looks} looks (it is there 1.8 s of each 2 s)")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_turfoutline(case, golden):
    """TGMC order on a floor (T3, scenes/turfoutline -D SIDE): an override copy of a turf with a 1 px outline. In
    SIDE_MAP BYOND 516 shows the ring's north and west edges (scene shot): rows from the north, and in a row the
    west turf first. OD drew a row from the east (the TOPDOWN order), so the ring showed its north and east edges.
    -D TDL: the turfs at TOPDOWN_LAYER + 2, as TGMC's floors: BYOND shows the west and south edges (from the
    south-west, no rows; also the TGMC tour's looks_order_floor). Checked by draw order (probe screen): a
    neighbour drawn before the copy leaves that edge seen."""
    p = Probe("odprobe")
    fails = []
    # defines: the edges BYOND shows
    for defs, seen in ((("SIDE",), {"north", "west"}), (("SIDE", "TDL"), {"south", "west"})):
        odh("scene", case, 300, 300, "--od-only", "--wait", 0, "--cvar", p.cvar, *sum((["-D", d] for d in defs), []))
        try:
            s = p.wait_ready(timeout=20)
            for _ in range(40):
                if any(x["name"] == "copy" for x in s["sprites"]):
                    break
                time.sleep(0.1)
                s = p.screen()
        except ProbeError as e:
            return [f"{case}: probe: {e}"]
        order = [(x["name"], round(x["x"]), round(x["y"])) for x in s["sprites"]]
        copy = next((o for o in order if o[0] == "copy"), None)
        if not copy:
            fails.append(f"{case} {defs}: copy not drawn")
            continue
        at = order.index(copy)
        cx, cy = copy[1] + 1, copy[2] + 1  # the ring makes the copy 1 px bigger on each side
        shown = set()
        for side, (dx, dy) in {"west": (-32, 0), "east": (32, 0), "north": (0, -32), "south": (0, 32)}.items():
            i = next((i for i, o in enumerate(order) if o == ("turf", cx + dx, cy + dy)), None)
            if i is None:
                fails.append(f"{case} {defs}: {side} turf not found")
            elif i < at:
                shown.add(side)
        if shown != seen:
            fails.append(f"{case} {'+'.join(defs)}: ring edges seen {sorted(shown)}, BYOND {sorted(seen)}")
    return fails


def run_screenrange(case, golden):
    """A screen object stretched over six tiles ("4:16,2:16 to 9:16,2:16", scenes/screenrange) takes clicks on each
    tile, as it is drawn on each. TGMC's storage slots are such an object: OD's mouse map had only its first tile, so
    an item could go into a belt only by a click on the first slot (T6)."""
    clicks = HERE.parent / "scenes" / case / "clicks_od.txt"
    p = Probe("odprobe")
    odh("scene", case, 640, 480, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []
    try:
        s = p.wait_ready()
        box = p.find(s, name="boxes")
        if not box:
            return [f"{case}: no boxes sprite in the probe screen dump"]
        b = box[0]
        for i in range(6):
            r = p.pick(b["x"] + 16 + 32 * i, b["y"] + 16)
            if r.get("name") != "boxes":
                fails.append(f"{case}: pick on tile {i + 1} gave {r.get('name') or r.get('atom')}")
        p.mouse(b["x"] + 8 + 32 * 5, b["y"] + 16, "left")  # the left half of tile 6: x 9:24
        deadline = time.time() + 3
        text = ""
        while time.time() < deadline and "click" not in text:
            text = clicks.read_text("utf-8", "replace") if clicks.exists() else ""
            time.sleep(0.1)
        if not text.startswith("click 9:"):
            fails.append(f"{case}: a click on tile 6 gave {text.strip() or 'no Click()'}, want screen-loc 9:..")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_badscreenloc(case, golden):
    """Screen objects with a screen_loc BYOND can't read ("MAP_PREVIEW_0;1,1" as Goonstation's character preview,
    "foo;bar") are not drawn; "2,2" is (BYOND shot: only green). OD drew the bad ones at 1,1."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    fails = []
    try:
        s = p.wait_ready()
        if not p.find(s, name="green"):
            fails.append(f"{case}: the 2,2 object (green) is not drawn")
        for bad in ("red", "blue", "yellow"):
            if p.find(s, name=bad):
                fails.append(f"{case}: {bad} is drawn, BYOND does not draw it")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def _dump_colours(p, ms, points, names):
    """framedump of about `ms` ms; per kept frame (ms, {point name: colour letter}). `points` are render-target
    pixels (probe screen coordinates); the window shows the map scaled to fit and centred."""
    from PIL import Image
    shot = p.screen()
    rw, rh = shot["width"], shot["height"]
    rate = float(p.framedump(60, 1)["ms"]) / 60  # ms per frame here
    p.framedump(int(ms / max(rate, 1)), 400)
    files = sorted((p.dir / "framedump").glob("*.png"), key=lambda f: int(f.stem.split("_")[0]))
    rows = []
    for f in files:
        im = Image.open(f).convert("RGB")
        scale = min(im.size[0] / rw, im.size[1] / rh)
        ox, oy = (im.size[0] - rw * scale) / 2, (im.size[1] - rh * scale) / 2
        rows.append((int(f.stem.split("_")[1]), {k: names.get(im.getpixel((int(ox + x * scale), int(oy + y * scale))), "?")
                                                for k, (x, y) in points.items()}))
    return rows


def run_animrestart(case, golden):
    """Icon animations and appearance changes (scenes/animrestart, G10: /tg/ airlocks stuttered while opening).
    BYOND (filmed 2026-12-05): a change of opacity or name does not start an icon animation again, and an overlay
    runs on its parent's clock: its play-once state plays when the parent's icon_state changes, and shows its last
    frame when the overlay alone is added. OD started the animation again on any appearance change ("main" stayed
    red; "door" went back to black at the opacity change) and started each overlay when it was made."""
    p = Probe("odprobe", timeout=30)
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    p.wait_ready()
    time.sleep(1)
    # Places from "ctrl" at (2,6): an object with no icon of its own has no texture, so no place in the probe
    ctrl = [s for s in p.screen()["sprites"] if s.get("name") == "ctrl"]
    if not ctrl:
        return [f"{case}: ctrl not seen"]
    tiles = {"ctrl": (2, 6), "main": (4, 6), "ovl": (6, 6), "door": (4, 3), "doorovl": (6, 3), "doornew": (8, 3)}
    cx, cy = ctrl[0]["x"] + 16, ctrl[0]["y"] + 16
    pos = {k: (cx + (tx - 2) * 32, cy - (ty - 6) * 32) for k, (tx, ty) in tiles.items()}
    names = {(255, 0, 0): "R", (0, 255, 0): "G", (0, 0, 255): "B", (255, 255, 0): "Y", (0, 0, 0): "K",
             (255, 255, 255): "W", (96, 96, 96): "."}
    rows = _dump_colours(p, 7000, pos, names)
    if not rows or rows[-1][0] < 4000:
        return [f"{case}: {len(rows)} frames, {rows[-1][0] if rows else 0} ms: too few to judge"]
    fails = []
    runs = {k: [] for k in pos}
    for ms, c in rows:
        for k in pos:
            if not runs[k] or runs[k][-1][1] != c[k]:
                runs[k].append((ms, c[k]))
    text = {k: " ".join(f"{c}@{ms}" for ms, c in v) for k, v in runs.items()}
    print(f"  {case}: {len(rows)} frames to {rows[-1][0]} ms")
    for k, v in text.items():
        print(f"    {k:8s} {v[:300]}")
    for k in ("main", "ovl"):
        if [c for _, c in runs[k]] != [c for _, c in runs["ctrl"]]:
            fails.append(f"{case}: {k} does not cycle with ctrl (opacity changes started it again): {text[k][:160]}")
    order = "KRGBYW"
    for k in ("door", "doornew"):
        seq = "".join(c for _, c in runs[k])
        for part in seq.split("."):
            if any(order.index(a) > order.index(b) for a, b in zip(part, part[1:]) if a in order and b in order):
                fails.append(f"{case}: {k} went back in its play-once animation: {part} ({text[k][:160]})")
                break
        if not any(sum(c in part for c in order) >= 5 for part in seq.split(".")):
            fails.append(f"{case}: {k} did not play its animation: {seq}")
    if set(c for _, c in runs["doorovl"]) - {"W", "."}:
        fails.append(f"{case}: doorovl must show only its last frame (BYOND): {text['doorovl'][:160]}")
    return fails


def run_filteranim(case, golden):
    """animate() of a filter (scenes/filteranim; /tg/ healthdoll wound outline). The filter's vars as drawn (probe
    screen "filters") must change over time: "pulse" outline alpha up and down, "grow" blur size beside the arrow's own
    pixel_y animation, "resync" after animate(F) and a new start. OD ignored animate() of a filter: no change."""
    p = Probe("odprobe", timeout=30)
    odh("scene", case, 400, 400, "--od-only", "--wait", 1, "--cvar", p.cvar)
    p.wait_ready()
    seen = {"pulse": set(), "grow": set(), "resync": set()}
    ys = set()
    t0 = time.time()
    while time.time() - t0 < 4:
        for s in p.screen()["sprites"]:
            n = s.get("name")
            if n in seen and s.get("filters"):
                seen[n].add(s["filters"])
            if n == "grow":
                ys.add(round(s["y"]))
        time.sleep(0.05)
    fails = [f"{case}: {n}: {len(v)} filter looks in 4 s, want many" for n, v in seen.items() if len(v) < 5]
    if len(ys) < 3:
        fails.append(f"{case}: grow's own pixel_y animation stopped: y {sorted(ys)}")
    return fails


def run_stasisbed(case, golden):
    """TG-13 (/tg/ stasis bed "on" glow; scenes/stasisbed, BYOND shot byond.png). The glow is an alpha-animated
    vis_contents obj with VIS_INHERIT_DIR and its own dir south. Once the 5 s fades end, each bed tile must match its
    reference tile (a bed with a plain "stasis_on" overlay): the east bed and the bed turned east at 2 s as the east
    reference, south and churned (out of vis_contents and back every 0.5 s) as the south one, the bed turned off as
    the plain bed. Release 48575182 drew an animated vis item with its own dir (fixed by TG-25, 62c18eee)."""
    from PIL import Image, ImageChops, ImageStat
    odh("scene", case, 400, 400, "--od-only", "--wait", 8, "--shot")
    im = Image.open(OUT / f"scene_{case}_od.png").convert("RGB")
    tile = 361 / 7

    def crop(x, y):
        return im.crop((round(19 + (x - 1) * tile), round(31 + 361 - y * tile),
                        round(19 + x * tile), round(31 + 361 - (y - 1) * tile)))

    want = {"east 4,5": ((4, 5), (4, 3)), "turned 4,1": ((4, 1), (4, 3)), "south 2,5": ((2, 5), (2, 3)),
            "churned 2,1": ((2, 1), (2, 3)), "off 6,5": ((6, 5), (6, 3))}
    fails = []
    for name, (bed, ref) in want.items():
        diff = sum(ImageStat.Stat(ImageChops.difference(crop(*bed), crop(*ref))).mean) / 3
        if diff > 2:
            fails.append(f"{case}: {name} differs from its reference by {diff:.1f} (mean per channel)")
    return fails


def run_filterremove(case, golden):
    """TG-10 (/tg/ grav gen filter stays; scenes/filterremove). A filter with a loop = -1 animate() is taken out by
    filters = a list without it (tg remove_filter) at 3 s: "grav" must have no filter, "keep" only its green outline;
    at 4 s "keep" gets a blue outline (filters = null, then a new list). BYOND shot byond.png. OD kept the animated
    list: the red outline stayed and the blue never came."""
    p = Probe("odprobe", timeout=30)
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    last = {}
    t0 = time.time()
    while time.time() - t0 < 9:
        for s in p.screen()["sprites"]:
            if s.get("name") in ("grav", "keep"):
                last[s["name"]] = s.get("filters")
        if "grav" in last and last["grav"] is None and "(0, 0, 1, 1)" in (last.get("keep") or "") and \
                (last.get("keep") or "").count("outline") == 1:
            return []
        time.sleep(0.05)
    return [f"{case}: after the removal grav filters {last.get('grav')!r}, keep {last.get('keep')!r} "
            f"(want none, one blue outline)"]


def grad_origin(im):
    """Top left of cell 0 of a filter scene (scenes/ripple, scenes/rays): an unfiltered grad.dmi icon whose top
    left pixel is R = G = 32, B = 128. Cells are 64 px boxes 96 px apart, 6 a row."""
    px = im.load()
    for y in range(im.height):
        for x in range(im.width):
            r, g, b = px[x, y][:3]
            if 126 <= b <= 130 and abs(r - 32) <= 1 and abs(g - 32) <= 1:
                return x, y
    return None


def grad_cell_diffs(a, b, cells, margin=16, off=4):
    """{cell: (mean abs difference per channel, % of pixels off by more than off)} of two shots of a filter scene,
    cells aligned on cell 0"""
    from PIL import ImageChops, ImageStat
    oa, ob = grad_origin(a), grad_origin(b)
    if oa is None or ob is None:
        return None
    res = {}
    for i in cells:
        dx, dy = 96 * (i % 6) - margin, 96 * (i // 6) - margin
        box = lambda o: (o[0] + dx, o[1] + dy, o[0] + dx + 64 + 2 * margin, o[1] + dy + 64 + 2 * margin)
        diff = ImageChops.difference(a.crop(box(oa)), b.crop(box(ob)))
        worst = [max(p) for p in diff.getdata()]
        res[i] = (sum(ImageStat.Stat(diff).mean) / 3, 100 * sum(w > off for w in worst) / len(worst))
    return res


def grab_frames(p, count, gap):
    """count frames of the map (probe framedump), gap s apart, as RGB images"""
    from PIL import Image
    dump_dir = p.dir / "framedump"
    frames = []
    for _ in range(count):
        for f in dump_dir.glob("*.png"):
            f.unlink()
        p.framedump(1, 1)
        got = sorted(dump_dir.glob("*.png"))
        if got:
            frames.append(Image.open(got[-1]).convert("RGB"))
        time.sleep(gap)
    return frames


def run_ripple(case, golden):
    """TG-11 (/tg/ stasis patient: the ripple filter was not drawn, empty shader). scenes/ripple: 18 cells, each a
    64 px icon that codes its own pixel places, with ripple parameters varied (and two ripples on one atom); BYOND
    shot byond.png. BYOND reads the image at r + size sin(2pi (radius - r) / repeat) / (1 + 2.5 falloff u^2),
    u = (radius - r) / repeat, bilinear: OD is within 1 of 255 per channel on cells 0-17. Cell 18, two ripples:
    BYOND adds the moves in one pass, OD runs one after the other (0.4% of pixels off by 5 to 10). Before: no move."""
    from PIL import Image
    p = Probe("odprobe", timeout=30)
    odh("scene", case, 640, 500, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    frames = grab_frames(p, 1, 0)
    if not frames:
        return [f"{case}: no frame filmed"]
    diffs = grad_cell_diffs(frames[0], Image.open(SCENES / case / "byond.png").convert("RGB"), range(19))
    if diffs is None:
        return [f"{case}: cell 0 not found"]
    print(f"  {case}: " + " ".join(f"{i}:{d:.2f}/{o:.1f}%" for i, (d, o) in diffs.items()))
    return [f"{case}: cell {i} differs from BYOND by {d:.2f} (mean per channel), {o:.1f}% of pixels by more than 4 "
            f"(want < 1 and < {1 if i == 18 else 0.2}%)" for i, (d, o) in diffs.items()
            if d >= 1 or o >= (1 if i == 18 else 0.2)]


def ripple_fit(im, repeat=8, falloff=1):
    """scenes/ripple -D ANIM, cell 1: (t, mean error px, pixels moved) of the best t in 0..1 for tg's stasis step
    (radius 32t, size 2(1 - t)), from the coded offsets on a 2 px grid"""
    import math
    o = grad_origin(im)
    if o is None:
        return None
    px = im.load()
    bx, by = o[0] + 96, o[1]
    pts = []
    for y in range(by + 2, by + 62, 2):
        for x in range(bx + 2, bx + 62, 2):
            r, g, b = px[x, y]
            if not 126 <= b <= 130:
                continue
            qx, qy = x - bx + 0.5, y - by + 0.5
            dx, dy = qx - 32, qy - 32
            d = math.hypot(dx, dy)
            if d >= 1:
                pts.append((d, ((r - 32) / 3 + 0.5 - qx) * dx / d + ((g - 32) / 3 + 0.5 - qy) * dy / d))

    def model(d, t):
        rad, size = 32 * t, 2 * (1 - t)
        if d >= rad:
            return 0.0
        u = (rad - d) / repeat
        return size * math.sin(2 * math.pi * u) / (1 + 2.5 * falloff * u * u)

    err, t = min((sum(abs(off - model(d, t / 100)) for d, off in pts) / len(pts), t / 100) for t in range(101))
    return t, err, sum(abs(off) > 0.4 for _, off in pts)


def run_rippleanim(case, golden):
    """TG-11/TG-13: tg's stasis ripple loop (animate(F, radius = 0, size = 2, JUMP_EASING, loop = -1), then radius 32
    and size 0 in 1.5 s) on scenes/ripple -D ANIM. Frames 0.25 s apart: each fits the step at some t (mean error
    under 0.1 px; BYOND frames 0.00 to 0.04) and the rings move (t spread over 0.3). Before: no ripple drawn, and the
    loop stood at its end (a first step with no change had no vars)."""
    p = Probe("odprobe", timeout=30)
    odh("scene", "ripple", 640, 500, "--od-only", "--wait", 0, "-D", "ANIM", "--cvar", p.cvar)
    p.wait_ready()
    fits = [ripple_fit(f) for f in grab_frames(p, 6, 0.25)]
    fits = [f for f in fits if f]
    print(f"  {case}: " + " ".join(f"t{t:.2f}/e{e:.3f}/m{m}" for t, e, m in fits))
    fails = [f"{case}: frame fits t {t:.2f} with error {e:.3f} px (want < 0.1)" for t, e, m in fits if e >= 0.1]
    moving = [t for t, e, m in fits if m >= 10]
    if len(moving) < 3 or max(moving) - min(moving) < 0.3:
        fails.append(f"{case}: rings in {len(moving)} of {len(fits)} frames, t {[round(t, 2) for t in moving]} (want 3+, spread 0.3+)")
    return fails


def run_stasispatient(case, golden):
    """TG-13: /tg/ stasis patient. scenes/stasispatient: a KEEP_TOGETHER human of tg's body part and scrubs icons with
    tg's "stasis_status_ripple" (WAVE_BOUNDED) at still points of its loop, standing and lying on running beds of each
    dir, and a big ripple (size 4, radius 20) with and without KEEP_TOGETHER. Each cell against BYOND's byond.png:
    mean under 0.3, under 1% of pixels off by more than 4. Before: the ripple took the group's premultiplied image as
    straight alpha, a light fringe round the body (mean 0.6-2.2, 1-3% off). Left: on a group, WAVE_BOUNDED cuts at
    the group texture, not the icon (feet pulled 1-2 px below the icon in the big cells, max 39)."""
    from PIL import Image
    measure = scene_module(case, "measure")
    p = Probe("odprobe", timeout=30)
    odh("scene", case, 420, 340, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    frames = grab_frames(p, 1, 0)
    if not frames:
        return [f"{case}: no frame filmed"]
    frames[0].save(OUT / f"{case}_od_frame.png")
    res = measure.compare(frames[0], Image.open(SCENES / case / "byond.png"))
    if res is None:
        return [f"{case}: map not found"]
    print(f"  {case}: " + " ".join(f"{n}:{m:.2f}/{s:.1f}%/{mx}/{oa}-{ob}" for n, (m, s, mx, oa, ob) in res.items()))
    return [f"{case}: {n} differs from BYOND by {m:.2f} (mean per channel), {s:.1f}% of pixels by more than 4"
            for n, (m, s, mx, oa, ob) in res.items() if m >= 0.3 or s >= 1]


def rays_stats(im, cell, rr=12):
    """scenes/rays: (share of angles lit, mean brightness at r rr, radius where the brightest ray ends, the angular
    profile) of a cell, its centre the middle of the 64 px box"""
    import math
    o = grad_origin(im)
    px = im.load()
    mx, my = o[0] + 96 * (cell % 6) + 32, o[1] + 96 * (cell // 6) + 32

    def val(x, y):
        p = px[min(max(int(x), 0), im.width - 1), min(max(int(y), 0), im.height - 1)]
        return max(p)

    prof = [val(mx + rr * math.cos(math.radians(t)), my - rr * math.sin(math.radians(t))) for t in range(360)]
    k = max(range(360), key=lambda i: prof[i])
    dx, dy = math.cos(math.radians(k)), -math.sin(math.radians(k))
    zero = next((r for r in range(8, 64) if val(mx + r * dx, my + r * dy) < 3), 64)
    return sum(v > 2 for v in prof) / 360, sum(prof) / 360, zero, prof


def run_rays(case, golden):
    """TG-11 ("rays filter not implemented": the client used empty.swsl). scenes/rays: 29 cells, parameters varied,
    BYOND shot byond.png. BYOND: strength n = 0.5 + gradient noise of (angle * floor(density), offset), A = (n -
    threshold) / (1 - threshold), linear fade to 0 at size * (1 - factor + factor A) (factor cut to 0..1), density 20
    when not given; FILTER_UNDERLAY draws the image over the rays, FILTER_OVERLAY alone the rays over it, no flag the
    rays alone. The noise is not BYOND's, so each cell is compared by its numbers at r 12: share of angles lit within
    0.25, mean brightness within 0.2x to 5x, the brightest ray's end within 5 px; colour, flags and a 32 px icon
    (rays past it) as BYOND. Before: no rays."""
    from PIL import Image, ImageStat
    p = Probe("odprobe", timeout=30)
    odh("scene", case, 640, 600, "--od-only", "--wait", 0, "--cvar", p.cvar)
    p.wait_ready()
    frames = grab_frames(p, 1, 0)
    if not frames or grad_origin(frames[0]) is None:
        return [f"{case}: no frame with cell 0"]
    od, by = frames[0], Image.open(SCENES / case / "byond.png").convert("RGB")
    fails, line = [], []
    for c in (1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 18, 19, 20, 21, 22, 23, 24, 25, 26, 28):
        lo, mo, zo, _ = rays_stats(od, c)
        lb, mb, zb, _ = rays_stats(by, c)
        line.append(f"{c}:{lo:.2f}/{mo:.0f}/{zo}~{lb:.2f}/{mb:.0f}/{zb}")
        if mb < 1:
            if mo >= 1:
                fails.append(f"{case}: cell {c} has rays (mean {mo:.1f}), BYOND none")
        elif mb < 5:  # a few faint rays (threshold 0.8): which ones is the noise's choice
            if mo < 0.3:
                fails.append(f"{case}: cell {c} has no rays (mean {mo:.1f}), BYOND a few ({mb:.1f})")
        elif abs(lo - lb) > 0.25 or not 0.2 <= mo / mb <= 5 or abs(zo - zb) > 5:
            fails.append(f"{case}: cell {c} lit {lo:.2f} mean {mo:.1f} end {zo} px, BYOND {lb:.2f} {mb:.1f} {zb}")
    print(f"  {case}: " + " ".join(line))

    def box(im, c, inset=0):
        o = grad_origin(im)
        x, y = o[0] + 96 * (c % 6), o[1] + 96 * (c // 6)
        return im.crop((x + inset, y + inset, x + 64 - inset, y + 64 - inset))

    # Colour: red rays have no green or blue; green ones no red
    for c, main, other in ((11, 0, 1), (12, 1, 0)):
        m = ImageStat.Stat(box(od, c)).mean
        if m[main] < 5 or m[other] > m[main] / 5:
            fails.append(f"{case}: cell {c} channel means {[round(v, 1) for v in m]}, want only channel {main}")
    # Flags on the code icon: UNDERLAY and both hide the rays, OVERLAY shows them, none draws the rays alone
    base = ImageStat.Stat(box(od, 0)).mean
    for c in (15, 16):
        m = ImageStat.Stat(box(od, c)).mean
        if max(abs(a - b) for a, b in zip(m, base)) > 1:
            fails.append(f"{case}: cell {c} (rays under the icon) differs from the icon: {m} / {base}")
    if sum(ImageStat.Stat(box(od, 14)).mean) - sum(base) < 12:
        fails.append(f"{case}: cell 14 (FILTER_OVERLAY) shows no rays over the icon")
    corners = [box(od, 29).getpixel(q) for q in ((1, 1), (62, 1), (1, 62), (62, 62))]
    if max(max(q) for q in corners) > 5:
        fails.append(f"{case}: cell 29 (flags 0) still draws the icon: corners {corners}")
    return fails


def run_raysanim(case, golden):
    """TG-11: tg's supermatter animates a rays filter's offset (animate(offset = 10, 10 s, loop)). scenes/rays
    -D ANIM: frames 0.3 s apart each have rays (cell 2 at r 12: a fifth of the angles lit or more) and the rays move
    (BYOND: profile correlation of frames 0.25 s apart -0.2 to 0.7). Before: no rays."""
    import math
    p = Probe("odprobe", timeout=30)
    odh("scene", "rays", 640, 600, "--od-only", "--wait", 0, "-D", "ANIM", "--cvar", p.cvar)
    p.wait_ready()
    stats = [rays_stats(f, 2) for f in grab_frames(p, 5, 0.3) if grad_origin(f) is not None]

    def corr(a, b):
        ma, mb = sum(a) / len(a), sum(b) / len(b)
        den = math.sqrt(sum((x - ma) ** 2 for x in a) * sum((y - mb) ** 2 for y in b)) or 1
        return sum((x - ma) * (y - mb) for x, y in zip(a, b)) / den

    cors = [corr(a[3], b[3]) for a, b in zip(stats, stats[1:])]
    print(f"  {case}: lit {[round(s[0], 2) for s in stats]} corr {[round(c, 2) for c in cors]}")
    fails = [f"{case}: frame {i} lit {s[0]:.2f} (want 0.2+)" for i, s in enumerate(stats) if s[0] < 0.2]
    if len(stats) < 4 or sum(c < 0.8 for c in cors) < 2:
        fails.append(f"{case}: rays do not move: correlations {[round(c, 2) for c in cors]}")
    return fails


SOUND_START_FRAMES = 6  # message to sound start, 3-4 on a quiet machine; 100 ms at 60 fps


def run_soundcheck(case, golden):
    """TGMC sound (T23, scenes/soundcheck): what the client gives OpenAL for each DM sound, read with the probe
    "sounds" (test clients are silent). Wanted (BYOND reference, FMOD Ex): one source per sound; no reverb for a sound
    whose echo Room is -10000 (TGMC's /sound default) or for a non-3D sound; the room reverb for a 3D sound with no
    echo; no HRTF; x right, y up, z ahead from the listener, full volume within falloff, then falloff / distance;
    pitch from frequency; SOUND_UPDATE changes the volume of the playing sound; an auto channel is not taken by a
    numbered one."""
    p = Probe("odprobe")
    odh("scene", case, 320, 320, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.send("sounds", "clear")  # the last case's sounds
        # Now, not at login: a fresh client at world.fps 20 is ready after 120 frames (6 s), and the sounds end
        p.command("playsounds")
        deadline = time.time() + 15
        log = None
        while time.time() < deadline:
            log = p.send("sounds")
            if any(s["kind"] == "play" and s["channel"] == 141 for s in log["sounds"]):
                break
            time.sleep(0.1)
        time.sleep(0.3)  # an audio tick or more: sources placed by the engine have their position
        log = p.send("sounds")
        (OUT / "soundcheck_od.json").write_text(json.dumps(log, indent=1), "utf-8")
        sounds = log["sounds"]
        plays = [s for s in sounds if s["kind"] == "play"]
        by_ch = {}
        for s in plays:
            by_ch.setdefault(s["channel"], []).append(s)
        msgs = [s for s in sounds if s["kind"] == "message"]
        if len(plays) != len(msgs):
            fails.append(f"{case}: {len(msgs)} sound messages gave {len(plays)} plays, want one each")
        # Message to sound start: BYOND starts it at once. OD loads the file, then the engine starts the source on
        # its next audio update (30 a second).
        msg_ms = {}
        for s in msgs:
            msg_ms.setdefault(s["channel"], []).append(s["ms"])
        msg_frame = {}
        for s in msgs:
            msg_frame.setdefault(s["channel"], []).append(s.get("frame"))
        late, times = [], []
        for s in plays:
            sent = msg_ms.get(s["channel"]) or []
            t = sent.pop(0) if sent else None
            sent_frames = msg_frame.get(s["channel"]) or []
            f0 = sent_frames.pop(0) if sent_frames else None
            if t is None or s.get("start_ms") is None:
                late.append(f"{s['channel']}:never")
                continue
            frames = s["start_frame"] - f0 if s.get("start_frame") is not None and f0 is not None else None
            times.append(f"{s['channel']}:{s['ms'] - t:.0f}+{s['start_ms'] - s['ms']:.0f}({frames}f)")
            # Late in ms and in client frames: other work on the machine makes frames long, so ms alone failed
            # under load (HARNESS-5: 101 ms in 2 frames). A sound that waits for something starts frames later.
            if s["start_ms"] - t > 100 and (frames is None or frames > SOUND_START_FRAMES):
                late.append(f"{s['channel']}:{s['start_ms'] - t:.0f}ms/{frames}f")
        print(f"  {case}: message to play + play to start, ms: {' '.join(times)}", flush=True)
        if late:
            fails.append(f"{case}: sounds started late (channel:ms/frames from message, want < 100 ms or at most "
                         f"{SOUND_START_FRAMES} frames): {', '.join(late)}")
        if log["listener"]["hrtf"]:
            fails.append(f"{case}: HRTF on, BYOND (FMOD Ex) pans without it")

        def al(s):
            return s["al"] or s["al_start"] or {}

        for ch in range(101, 109):
            s = (by_ch.get(ch) or [None])[0]
            if not s:
                fails.append(f"{case}: no play on channel {ch}")
                continue
            a = al(s)
            if a.get("channels") == 2 and a.get("spatialize") != 1:
                fails.append(f"{case}: ch {ch} stereo file not spatialized (AL_SOURCE_SPATIALIZE_SOFT "
                             f"{a.get('spatialize')}): OpenAL plays it with no position or distance gain")
            if a.get("aux") or a.get("send_gain"):
                fails.append(f"{case}: ch {ch} reverb send {a.get('send_gain')} (aux {a.get('aux')}), want none: "
                             "echo Room -10000")
            x, y, z, falloff = s["x"], s["y"], s["z"], s["falloff"] or 1
            d = (x * x + y * y + z * z) ** 0.5
            want_gain = falloff / max(d, falloff)
            want_pan = x / d if d else 0
            got_gain = a.get("distance_gain", -1)
            got_pan = a.get("pan", -9)
            if abs(got_gain - want_gain) > 0.03 * want_gain or abs(got_pan - want_pan) > 0.03:
                fails.append(f"{case}: ch {ch} at x {x} y {y} z {z} falloff {falloff}: distance gain {got_gain:.3f}"
                             f" pan {got_pan:+.3f}, want {want_gain:.3f} {want_pan:+.3f} (distance {a.get('distance', 0):.2f},"
                             f" want {d:.2f})")
            if abs(a.get("gain", 0) - 0.5) > 0.01:
                fails.append(f"{case}: ch {ch} gain {a.get('gain')}, want 0.5 (volume 50)")
        for ch, want in ((101, 32000 / 44100), (102, 55000 / 44100), (140, 2.0), (141, 2.0)):
            s = (by_ch.get(ch) or [None])[0]
            if s and abs(al(s).get("pitch", 0) - want) > 0.01:
                fails.append(f"{case}: ch {ch} pitch {al(s).get('pitch')}, want {want:.3f}")
        g = (by_ch.get(120) or [None])[0]
        if g and (al(g).get("aux") or al(g).get("send_gain")):
            fails.append(f"{case}: non-3D sound (ch 120) has a reverb send, want none")
        r = (by_ch.get(121) or [None])[0]
        if r and not (al(r).get("aux") and al(r).get("send_gain", 0) > 0.99):
            fails.append(f"{case}: 3D sound with no echo (ch 121): send {al(r).get('send_gain')}, want the room reverb at 1")
        twice = by_ch.get(130, [])
        if len(twice) != 2 or not twice[1]["replaced"] or twice[0]["alive"]:
            fails.append(f"{case}: ch 130 sent twice: {[(t['replaced'], t['alive']) for t in twice]}, want the second"
                         " to replace the first")
        upd = (by_ch.get(131) or [None])[0]
        if not upd or not upd["alive"] or abs(al(upd).get("gain", 0) - 0.2) > 0.01:
            fails.append(f"{case}: ch 131 after SOUND_UPDATE volume 20: alive {upd and upd['alive']}, gain "
                         f"{upd and al(upd).get('gain')}, want playing at 0.2")
        if not any(s["channel"] == 0 and s["file"].endswith("tone_stereo.wav") for s in plays):
            fails.append(f"{case}: src << 'tone_stereo.wav' (a bare file, T77) did not play, want it played as "
                         "sound(file)")
        auto = (by_ch.get(0) or [None])[0]
        if not auto or not auto["alive"]:
            fails.append(f"{case}: the auto-channel sound stopped when channel 1 played (used "
                         f"{auto and auto['channel_used']})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


BLUR_SIZES = [0.6, 1.8, 2, 3, 5]


def blur_edges(png):
    """scenes/blurplane: {size: (10%-90% width of the white/black edges in map px, white level, black level)}"""
    from PIL import Image
    im = Image.open(png).convert("RGB")
    w, h = im.size
    px = im.load()
    blue = [(x, y) for y in range(h) for x in range(w) if px[x, y] == (0, 0, 255)]
    if not blue:
        return {}
    x0, y1 = min(p[0] for p in blue), max(p[1] for p in blue)
    tile = max(p[0] for p in blue) - x0 + 1
    out = {}
    for k, size in enumerate(BLUR_SIZES):
        cy = round(y1 + 1 - (2 * k + 0.5) * tile)
        if cy < 0:
            continue
        lum = [sum(px[x, cy]) / 3 for x in range(w)]
        widths = []
        for b in range(2, 8):
            edge = x0 + b * tile
            seg = lum[edge - tile // 2:edge + tile // 2]
            mn, mx = min(seg), max(seg)
            if mx - mn < 1:
                continue
            norm = [(v - mn) / (mx - mn) for v in seg]
            if seg[-1] < seg[0]:
                norm = [1 - v for v in norm]
            cross = []
            for t in (0.1, 0.9):
                cross.append(next((i - 1 + (t - norm[i - 1]) / (norm[i] - norm[i - 1])
                                   for i in range(1, len(norm)) if norm[i - 1] < t <= norm[i]), None))
            if None not in cross:
                widths.append((cross[1] - cross[0]) * 32 / tile)
        out[size] = (round(sum(widths) / len(widths), 2) if widths else None,
                     round(max(lum[x0 + i * tile + tile // 2] for i in (2, 4, 6))),
                     round(min(lum[x0 + i * tile + tile // 2] for i in (1, 3, 5))))
    return out


def run_blurplane(case, golden):
    """T11 (TGMC pain: eye blur, a blur filter of size 0.6 to 3 on the game render plate). BYOND's blur is a Gaussian
    with standard deviation `size` (scenes/blurplane, BYOND 516: the 10%-90% width of an edge is 2.5 to 2.6 times
    the size from size 1 up, in map px, at zoom 1 and 3). OD used a box of 2 * size + 1 px: narrower edges (size 5:
    8.7 px, BYOND 12.7), and for a size that is not a whole number fewer samples than the divisor, so the plane lost
    alpha (0.6: white 233 over grey, 1.8: 224). TGMC's plate then let the black under it through: the view 25 %
    darker at eye_blurry 2 (tour looks_eyeblur_2)."""
    golden_file = HERE / "golden" / f"client_{case}.json"
    if golden:
        odh("scene", case, 420, 420, "--wait", 3)
        golden_file.write_text(json.dumps(blur_edges(OUT / f"scene_{case}_by.png"), indent=1), "utf-8")
    else:
        odh("scene", case, 420, 420, "--od-only", "--wait", 2, "--shot")
    want = {float(k): v for k, v in json.loads(golden_file.read_text("utf-8")).items()}
    got = blur_edges(OUT / f"scene_{case}_od.png")
    print(f"  {case}: size: (width map px, white, black) OD {got}")
    fails = []
    for size, (width, white, black) in want.items():
        g = got.get(size)
        if not g or g[0] is None:
            fails.append(f"{case}: size {size}: no edge found ({g})")
        elif abs(g[0] - width) > max(0.5, 0.15 * width) or abs(g[1] - white) > 3 or abs(g[2] - black) > 3:
            fails.append(f"{case}: size {size}: edge {g[0]} map px, white {g[1]}, black {g[2]}; BYOND {width}, "
                         f"{white}, {black}")
    return fails


def run_bugreport(case, golden):
    """In-game bug report (MISC-17). .bugreport writes screenshot.png (the window's size), state.txt (commit, mob
    place, planes, screen objects) and, with the test switch, url.txt in place of the browser (no browser, folder
    window or clipboard in tests). The URL is short, for the right repo, with a body that decodes; nothing in it
    or the files has the user name, the machine name, a drive path or an IP address. In 10 s after it: a .bugreport
    the server sends is refused, Ctrl+Shift+F12 and the OpenDream menu entry run the report (and are held back by
    the 10 s limit). A game macro on Ctrl+Shift+F12 wins over the client's key."""
    import shutil
    from urllib.parse import urlparse, parse_qs
    from PIL import Image
    from probe import USER_DATA
    p = Probe("odprobe")
    events = SCENES / case / "events_od.txt"
    reports = USER_DATA / slot_name("odbugreport")
    shutil.rmtree(reports, ignore_errors=True)
    odh("scene", case, 640, 480, "--od-only", "--wait", 0)
    fails = []

    def wait_for(get, what, timeout=5):
        deadline = time.time() + timeout
        while time.time() < deadline:
            got = get()
            if got:
                return got
            time.sleep(0.05)
        fails.append(f"{case}: {what}")
        return None

    def events_has(text):
        return lambda: events.exists() and text in events.read_text("utf-8", "replace")

    try:
        p.wait_ready()
        if not wait_for(events_has("login"), "no login"):
            return fails
        p.set_cvar("opendream.bug_report_test", "true")
        p.set_cvar("opendream.bug_report_dir", slot_name("odbugreport"))
        title = "Test title & #1 café"
        p.command(f".bugreport {title}")
        folder = wait_for(lambda: next((d for d in reports.glob("*") if (d / "url.txt").exists()), None),
                          "no report folder with url.txt")
        if not folder:
            return fails
        state_text = (folder / "state.txt").read_text("utf-8")
        url = (folder / "url.txt").read_text("utf-8")
        state = json.loads(state_text)
        with Image.open(folder / "screenshot.png") as im:
            size, colours = f"{im.width}x{im.height}", len(im.convert("RGB").getcolors(1 << 16) or [])
        if size != state["window"]["size"] or colours < 2:
            fails.append(f"{case}: screenshot {size} with {colours} colours, window {state['window']['size']}")
        place = state["mob"]["place"] or {}
        if (place.get("x"), place.get("y"), place.get("z")) != (5, 8, 1) or state["mob"]["type"] != "/mob/walker":
            fails.append(f"{case}: mob {state['mob']}, want /mob/walker at 5,8,1")
        # "+": built with local changes; a client built later than the server has it alone
        same_commit = state["od_commit"].rstrip("+") == (state["server_od_commit"] or "").rstrip("+")
        if not state["od_commit"] or not same_commit or state["title"] != title:
            fails.append(f"{case}: commit {state['od_commit']} server {state['server_od_commit']} title {state['title']}")
        if state["game"] != "Bug Report Scene: café & #1":
            fails.append(f"{case}: game {state['game']!r}")
        if [pm["plane"] for pm in state["plane_masters"]] != [0] or \
                not any(s["name"] == "hud button" for s in state["screen_objects"]):
            fails.append(f"{case}: planes {state['plane_masters']} screen {state['screen_objects']}")
        if "output_lines" in state:
            fails.append(f"{case}: output lines in the state with the cvar off")
        q = parse_qs(urlparse(url).query)
        body = q.get("body", [""])[0]
        if not url.startswith("https://github.com/Arturlang/OpenDream/issues/new?") or len(url) >= 6000 or \
                q.get("title") != [title] or "Mob: `/mob/walker` at 5,8,1" not in body or \
                "Game: Bug Report Scene: café & #1" not in body or "Press Ctrl+V here" not in body:
            fails.append(f"{case}: url ({len(url)} chars) {url[:300]}")
        # The repo name is the user's choice; the query is what the report adds
        private = [x for x in (os.environ.get("USERNAME"), os.environ.get("COMPUTERNAME")) if x]
        for name, text in (("state.txt", state_text), ("url", urlparse(url).query + body)):
            hits = [x for x in private if x.lower() in text.lower()]
            hits += re.findall(r"\b\d{1,3}(?:\.\d{1,3}){3}\b|(?<![A-Za-z])[A-Za-z]:[\\/]|/home/|Users[\\/]", text)
            if hits:
                fails.append(f"{case}: {name} has private text: {hits[:5]}")

        def counts(made, refused, held, what):
            want = {"made": made, "refused": refused, "held": held}
            wait_for(lambda: p.send("bugreports") == want, f"{what}: {p.send('bugreports')}")

        # In the 10 s after: the server's .bugreport is refused; the key and the menu reach the report and wait
        p.command("server-bugreport")
        counts(1, 1, 0, "a server-sent .bugreport was not refused")
        r = p.send("keycombo", "F12", "ctrl", "shift")
        counts(1, 1, 1, f"Ctrl+Shift+F12 did not reach the report ({r})")
        # MISC-48: the skin has no menu bar: the entry is in the OpenDream submenu of the title bar menu
        items = []
        for _ in range(40):
            items = p.send("sysmenu")["items"]
            if "  Report a bug..." in items:
                break
            time.sleep(0.05)
        if "OpenDream>" not in items or "  Report a bug..." not in items:
            fails.append(f"{case}: title bar menu entries {items}")
        elif not p.send("sysmenu_select", "Report a bug...")["sent"]:
            fails.append(f"{case}: WM_SYSCOMMAND not sent")
        else:
            counts(1, 1, 2, "the title bar menu entry did not reach the report")
        if len([d for d in reports.glob("*") if d.is_dir()]) != 1:
            fails.append(f"{case}: more than one report in 10 s: {[d.name for d in reports.glob('*')]}")

        # The game's own macro on the key wins
        p.command("bind-bugkey")
        wait_for(events_has("bound Ctrl+Shift+F12"), "the game macro was not made")
        r = p.send("keycombo", "F12", "ctrl", "shift")
        wait_for(events_has("game macro Ctrl+Shift+F12"), f"the game macro did not run ({r})")
        if r.get("handled") or p.send("bugreports")["held"] != 2:
            fails.append(f"{case}: the client took the key from the game macro ({r}, {p.send('bugreports')})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_connectaddr(case, golden):
    """MISC-55 (the user: "connect screen uses last address"): the connect screen's address field showed
    127.0.0.1:1212 at every start. Now it shows the address of the last connect made from it (saved in the client's
    config); first run 127.0.0.1:26400; a command-line connect does not change it. The client runs with its own config
    file (ROBUST_CONFIG_FILE), never the user's: the user's client_config.toml must not change. Two client starts."""
    from probe import USER_DATA
    p = Probe("odprobe")
    config = USER_DATA / f"client_config_{slot_name('connectaddr')}.toml"
    user_config = USER_DATA / "client_config.toml"
    user_mtime = user_config.stat().st_mtime if user_config.exists() else None
    config.unlink(missing_ok=True)
    old_env = os.environ.get("ROBUST_CONFIG_FILE")
    os.environ["ROBUST_CONFIG_FILE"] = config.name
    fails = []

    def menu(timeout=8):
        """The connect screen after leaving the server (the probe's disconnect)"""
        p.send("disconnect")
        end = time.time() + timeout
        got = {}
        while time.time() < end:
            got = p.send("mainmenu")
            if got.get("state") == "MainMenuState":
                return got
            time.sleep(0.1)
        fails.append(f"{case}: no connect screen after leaving: {got}")
        return got

    try:
        odh("scene", "badscreenloc", 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
        p.wait_ready()
        got = menu()
        if got.get("address") != "127.0.0.1:26400":
            fails.append(f"{case}: first run: the field holds {got.get('address')}, want 127.0.0.1:26400")
        # Connect from the screen to an address with no server: it is kept all the same
        p.send("mainmenu", "127.0.0.1:1")
        saved = config.read_text("utf-8", "replace") if config.exists() else ""
        if "127.0.0.1:1\"" not in saved:
            fails.append(f"{case}: the client's config does not hold the address ({config.name}: {saved[:200]!r})")
        # A new client (with the same config file; it joins the scene by the command line), back to the screen
        odh("stop", "scene")
        odh("scene", "badscreenloc", 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
        p.wait_ready()
        got = menu()
        print(f"  {case}: after a restart the field holds {got.get('address')}")
        if got.get("address") != "127.0.0.1:1":
            fails.append(f"{case}: after a restart the field holds {got.get('address')}, want 127.0.0.1:1")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        if old_env is None:
            os.environ.pop("ROBUST_CONFIG_FILE", None)
        else:
            os.environ["ROBUST_CONFIG_FILE"] = old_env
        odh("stop", "scene")  # the next case gets a client of its own again
        config.unlink(missing_ok=True)
    if (user_config.stat().st_mtime if user_config.exists() else None) != user_mtime:
        fails.append(f"{case}: the user's client_config.toml changed")
    return fails


def run_odmenu(case, golden):
    """MISC-48: the client's "OpenDream" menu, after the skin's menus in the main window's menu bar. Its elements
    have fixed ids (opendream, opendream_...): the game lists them (winget menu.*), renames, disables, checks,
    re-orders (index) and removes them (parent=none) by winset, and a skin element with one of the ids is used in
    place of the client's copy. The user's pick is saved (client config) and is there after a restart; a game's
    check mark is for the session only. With no menu on the main window there is no bar (BYOND shows none): the
    entries are in menu opendream_menu. Ctrl+Shift+F12 still makes a report when the game removed the entry.
    MENU-105: options that need the game are the game's own menu elements in the Game submenu (opendream_game), made
    by winset (scene verb declare) or written in the skin (skin_nomenu.dmf). A game that has none shows none, and no
    submenu; one for something this round doesn't have is hidden, not greyed out.
    MISC-47: tg's winset(mainwindow, "is-fullscreen=true") was kept in the skin only; now the client takes it
    (a probe client only notes it: the window must not cover the screen) and the menu bar stays.
    The client runs with its own config file (ROBUST_CONFIG_FILE), never the user's. Two client starts."""
    import shutil
    from probe import USER_DATA
    p = Probe("odprobe")
    scene = SCENES / case
    events, results = scene / "events_od.txt", scene / "results_od.txt"
    config = USER_DATA / f"client_config_{slot_name('odmenu')}.toml"
    reports = USER_DATA / slot_name("odmenureport")
    config.unlink(missing_ok=True)
    shutil.rmtree(reports, ignore_errors=True)
    old_env = os.environ.get("ROBUST_CONFIG_FILE")
    os.environ["ROBUST_CONFIG_FILE"] = config.name
    fails = []

    def wait_for(get, what, timeout=5):
        deadline = time.time() + timeout
        while time.time() < deadline:
            got = get()
            if got:
                return got
            time.sleep(0.05)
        fails.append(f"{case}: {what}")
        return None

    def verb(name, done, *args):
        events.unlink(missing_ok=True)
        p.command(" ".join([name, *map(str, args)]))
        return wait_for(lambda: events.exists() and done in events.read_text("utf-8", "replace"), f"no '{done}'")

    def got_menu():
        results.unlink(missing_ok=True)
        verb("getmenu", "got menu")
        return dict(l.split("\t", 1) for l in results.read_text("utf-8").splitlines() if "\t" in l) \
            if results.exists() else {}

    def bar():
        r = p.send("menubar")
        return r["shown"], {m["title"]: m["entries"] for m in r["menus"]}

    def sysmenu_has(text, what, present=True):
        """The title bar menu once it has (or has not) the entry: it is made a frame later, on the window thread"""
        items = []
        for _ in range(40):
            items = p.send("sysmenu")["items"]
            if (text in items) == present:
                return items
            time.sleep(0.05)
        fails.append(f"{case}: {what}: {text!r} {'missing' if present else 'there'}: {items}")
        return items

    def start(*defines):
        odh("stop", "scene")
        odh("scene", case, 480, 360, "--od-only", "--wait", 0, *defines)
        p.wait_ready()
        wait_for(lambda: events.exists() and "login" in events.read_text("utf-8", "replace"), "no login")

    try:
        start()
        shown, menus = bar()
        od = menus.get("OpenDream", [])
        want = ["Report a bug...", "Reconnect", "-", "VSync", "Smooth rotations", "Smooth rotation quality>",
                "Draw pages without GPU (after restart)", "Performance display>", "Volume>", "Bug reports>", "Debug>"]
        if not shown or list(menus) != ["File", "OpenDream"] or \
                [e.replace(" ☑", "") for e in od if not e.startswith("  ")] != want:
            fails.append(f"{case}: menu bar shown={shown} {menus}, want File then OpenDream with {want}")
        if menus.get("File") != ["Quit", "Take screenshot"]:
            fails.append(f"{case}: File {menus.get('File')}: the skin's opendream_screenshot must be used, no copy")
        if "  Copy the files to the clipboard ☑" not in od or "  Add the last chat lines" not in od:
            fails.append(f"{case}: bug report options as the defaults: {od}")
        if "Report a bug..." in p.send("sysmenu")["items"]:
            fails.append(f"{case}: Report a bug... still in the title bar menu")

        def option(name):
            return [e.strip() for e in bar()[1].get("OpenDream", []) if name in e]

        def game_menu(name="Scene options"):
            """What's in the game's submenu, one level less indented. The skin names it."""
            od = bar()[1].get("OpenDream", [])
            if name + ">" not in od:
                return None
            rest = od[od.index(name + ">") + 1:]
            last = next((i for i, e in enumerate(rest) if not e.startswith("  ")), len(rest))
            return [e[2:] for e in rest[:last]]

        # The game adds its options. What the round doesn't have (no light, no picks) stays hidden, as does a
        # setting this client doesn't know
        verb("declare", "declared")
        want = ["Visuals>", "  Shuttle camera>", "    Ship up ☑", "    World up", "Thick fog", "Hud size>", "  Small", "  Large"]
        wait_for(lambda: game_menu() == want, f"the game's options: {game_menu()}, want {want}")
        if bar()[1].get("OpenDream", [])[-len(want) - 1:][:1] != ["Scene options>"]:
            fails.append(f"{case}: the game's isn't the last submenu: {bar()[1].get('OpenDream')}")
        verb("declare", "declared")
        if game_menu() != want:
            fails.append(f"{case}: added again (a new round): {game_menu()}, want the same")

        quality = [e.strip() for e in bar()[1].get("OpenDream", []) if "x resolution" in e]
        if quality != ["1x resolution", "2x resolution ☑", "4x resolution"]:
            fails.append(f"{case}: Smooth rotation quality: {quality}, want 1x, 2x (picked) and 4x")

        def camera(want_value):
            events.unlink(missing_ok=True)
            p.command("camread")
            return wait_for(lambda: events.exists() and f"camread {want_value}" in events.read_text("utf-8", "replace"),
                            f"the server reads the camera, want {want_value}")

        def pressed(element, log):
            events.unlink(missing_ok=True)
            p.send("menupress", element)
            return wait_for(lambda: events.exists() and log in events.read_text("utf-8", "replace"),
                            f"{element} pressed, no {log!r}")

        p.send("menupress", "opendream_shuttlecam_world")
        wait_for(lambda: option("World up") == ["World up ☑"] and option("Ship up") == ["Ship up"], f"World up pressed: {game_menu()}")
        camera(1)
        verb("camset", "camset ship", "ship")
        wait_for(lambda: option("Ship up") == ["Ship up ☑"] and option("World up") == ["World up"], f"the game's Ship up: {game_menu()}")
        camera(0)
        pressed("scene_fog", "fog 1")
        pressed("scene_fog", "fog 0")
        pressed("scene_hud_large", "hud 2")
        if (game_menu() or [])[-2:] != ["  Small", "  Large ☑"]:
            fails.append(f"{case}: Large pressed: {game_menu()}")

        # PERF-11: Engine lighting, off by default; the user's pick sets the cvar (saved below); the server's
        # od_light_force shows it checked and disabled, and back to the pick when it lets go
        def light_entry():
            return option("Engine lighting")

        if light_entry():
            fails.append(f"{case}: Engine lighting with no light from the game {light_entry()}, want none")
        verb("lightplane", "lightplane 1", 1)
        wait_for(light_entry, "engine light given: no Engine lighting")
        if light_entry() != ["Engine lighting"]:
            fails.append(f"{case}: Engine lighting at start {light_entry()}, want off")
        p.send("menupress", "opendream_enginelight")
        if wait_for(lambda: light_entry() == ["Engine lighting ☑"], f"Engine lighting not checked by a press: {light_entry()}") \
                and p.get_cvar("opendream.engine_lighting") not in ("true", "True", True):
            fails.append(f"{case}: Engine lighting pressed, cvar {p.get_cvar('opendream.engine_lighting')!r}")
        p.send("menupress", "opendream_enginelight")
        wait_for(lambda: light_entry() == ["Engine lighting"], f"Engine lighting not cleared by a second press: {light_entry()}")
        verb("lightforce", "lightforce 1", 1)
        wait_for(lambda: light_entry() == ["(off) Engine lighting ☑"], f"forced: entry {light_entry()}, want checked and off")
        verb("lightforce", "lightforce 0", 0)
        wait_for(lambda: light_entry() == ["Engine lighting"], f"unforced: entry {light_entry()}, want the pick (off)")

        # PERF-11 C: "Cast shadows" is one check mark (it was a submenu tg / SS14), the engine light's: hidden
        # with no engine light from the game. Checked = the SS14 look drawn: with engine lighting off it shows
        # unchecked (tg's drawn) and a press turns engine lighting on; the pick is kept while engine lighting is off
        def look_entry():
            return option("Cast shadows")

        def look_cvar(want):
            return p.get_cvar("opendream.light_look") in (want, str(want))

        wait_for(lambda: look_entry() == ["Cast shadows"], f"engine light given: {look_entry()}, want unchecked")
        p.send("menupress", "opendream_lightlook")
        wait_for(lambda: look_entry() == ["Cast shadows ☑"] and light_entry() == ["Engine lighting ☑"] and look_cvar(1),
                 f"SS14 look pressed: {look_entry()}, {light_entry()}, light_look {p.get_cvar('opendream.light_look')!r}, "
                 "want checked, Engine lighting checked, 1")
        p.send("menupress", "opendream_enginelight")
        wait_for(lambda: look_entry() == ["Cast shadows"] and light_entry() == ["Engine lighting"] and look_cvar(1),
                 f"engine lighting off: {look_entry()}, want tg's shown and the pick (1) kept")
        p.send("menupress", "opendream_enginelight")
        wait_for(lambda: look_entry() == ["Cast shadows ☑"], f"engine lighting on again: {look_entry()}, want checked")
        # Light effects, all on by default. They need engine lighting and a light plane
        def fx_entries():
            return option("Animated lights")

        def fill_entries():
            return [e.strip() for e in bar()[1].get("OpenDream", []) if "Shadow fill" in e or "Feathering" in e]

        def is_true(name):
            return p.get_cvar(name) in ("true", "True", True)

        wait_for(lambda: fx_entries() == ["Animated lights ☑"], f"light effects with engine light: {fx_entries()}")
        # MISC-61: Shadow fill and Feathering, each its own entry, on by default
        wait_for(lambda: fill_entries() == ["Shadow fill ☑", "Feathering ☑"], f"fill entries: {fill_entries()}")
        p.send("menupress", "opendream_lightfx_fill")
        p.send("menupress", "opendream_lightfx_feather")
        wait_for(lambda: fill_entries() == ["Shadow fill", "Feathering"] and not is_true("opendream.light_shadow_fill_on")
                 and not is_true("opendream.light_feather_on"), f"fill entries pressed: {fill_entries()}")
        p.send("menupress", "opendream_lightfx_fill")
        p.send("menupress", "opendream_lightfx_feather")
        wait_for(lambda: fill_entries() == ["Shadow fill ☑", "Feathering ☑"] and is_true("opendream.light_shadow_fill_on")
                 and is_true("opendream.light_feather_on"), f"fill entries back: {fill_entries()}")
        # On by default
        def wall_entry():
            return [e.strip() for e in bar()[1].get("OpenDream", []) if "Walls fade" in e]

        wait_for(lambda: wall_entry() == ["Walls fade ☑"], f"wall entry: {wall_entry()}, want checked")
        p.send("menupress", "opendream_lightfx_wallfade")
        wait_for(lambda: wall_entry() == ["Walls fade"] and not is_true("opendream.light_wall_fade"),
                 f"wall entry pressed: {wall_entry()}")
        p.send("menupress", "opendream_lightfx_wallfade")
        wait_for(lambda: wall_entry() == ["Walls fade ☑"] and is_true("opendream.light_wall_fade"),
                 f"wall entry back: {wall_entry()}")
        p.send("menupress", "opendream_lightfx_anim")
        wait_for(lambda: fx_entries() == ["Animated lights"] and
                 p.get_cvar("opendream.light_anim") in ("false", "False", False), f"Animated lights pressed: {fx_entries()}")
        p.send("menupress", "opendream_enginelight")
        wait_for(lambda: fx_entries() == ["(off) Animated lights"] and
                 fill_entries() == ["(off) Shadow fill ☑", "(off) Feathering ☑"],
                 f"engine lighting off: light effects {fx_entries()} {fill_entries()}, want disabled, picks kept")
        p.send("menupress", "opendream_enginelight")
        p.send("menupress", "opendream_lightfx_anim")
        wait_for(lambda: fx_entries() == ["Animated lights ☑"], f"light effects back: {fx_entries()}")
        p.send("menupress", "opendream_lightlook")
        wait_for(lambda: look_entry() == ["Cast shadows"] and look_cvar(0) and light_entry() == ["Engine lighting ☑"],
                 f"SS14 look pressed off: {look_entry()}, light_look {p.get_cvar('opendream.light_look')!r}, "
                 f"{light_entry()}, want unchecked, 0, Engine lighting kept")
        # The game's winset and winget of the entry (for the session)
        verb("lookset", "lookset 1 got true", 1)
        if not look_cvar(1) or look_entry() != ["Cast shadows ☑"]:
            fails.append(f"{case}: the game's winset of the look: {look_entry()}, {p.get_cvar('opendream.light_look')!r}")
        verb("lookset", "lookset 0 got false", 0)
        p.send("menupress", "opendream_enginelight")
        wait_for(lambda: light_entry() == ["Engine lighting"] and look_cvar(0), f"engine lighting off: {light_entry()}")
        verb("lightplane", "lightplane 0", 0)
        wait_for(lambda: not (look_entry() or light_entry() or option("Light effects") or fx_entries()),
                 f"engine light taken away: {game_menu()}")
        # PERF-11 B: Line of sight, hidden until the server lets players pick, whatever its own rule is
        def rays_entry():
            return option("Line of sight")

        verb("sightrays", "sightrays 1", 1)
        p.send("menupress", "opendream_sightrays")
        time.sleep(0.3)
        if rays_entry() or p.get_cvar("opendream.sight_picture") in ("true", "True", True):
            fails.append(f"{case}: Line of sight with no pick allowed: {rays_entry()}, want none and no change by a press")
        # The shading is drawn, so its Feathering is there without engine light
        wait_for(lambda: option("Feathering") == ["Feathering ☑"], f"server rays on: Feathering {option('Feathering')}")
        verb("sightrays", "sightrays 0", 0)
        wait_for(lambda: not option("Feathering"), f"server rays off: Feathering {option('Feathering')}")
        # The server lets players pick (od_sight_picture_choice): a press sets this player's picture rule (saved); the
        # server's rule stays; taken back: the entry goes
        verb("sightchoice", "sightchoice 1", 1)
        wait_for(lambda: rays_entry() == ["Line of sight"], f"picks allowed: entry {rays_entry()}, want unchecked and on")
        p.send("menupress", "opendream_sightrays")
        if wait_for(lambda: rays_entry() == ["Line of sight ☑"], f"Line of sight not checked by a press: {rays_entry()}") \
                and p.get_cvar("opendream.sight_picture") not in ("true", "True", True):
            fails.append(f"{case}: Line of sight pressed, cvar {p.get_cvar('opendream.sight_picture')!r}")
        if p.get_cvar("opendream.sight_rays") not in ("false", "False", False):
            fails.append(f"{case}: a player's pick changed the server's rule: {p.get_cvar('opendream.sight_rays')!r}")
        verb("sightchoice", "sightchoice 0", 0)
        wait_for(lambda: not rays_entry(), f"picks taken back: entry {rays_entry()}, want none")

        # PHYS-2: Zero-g pixel movement, off by default and hidden until the game offers it (od_zerog_walk_choice);
        # the server reads each player's pick (od_zerog_walk); a game's winset sets it for the session
        def zg_entry():
            return option("Zero-g pixel movement")

        def zg_pick(want):
            events.unlink(missing_ok=True)
            p.command("zgpick")
            return wait_for(lambda: events.exists() and f"zgpick {want} mob {want}" in events.read_text("utf-8", "replace"),
                            f"server reads the zero-g pick as {events.read_text('utf-8', 'replace').strip() if events.exists() else '?'}, want {want}")

        if zg_entry():
            fails.append(f"{case}: Zero-g pixel movement at start {zg_entry()}, want none")
        if p.get_cvar("opendream.zerog_walk") not in ("false", "False", False):
            fails.append(f"{case}: zerog_walk at start {p.get_cvar('opendream.zerog_walk')!r}, want false")
        p.send("menupress", "opendream_zerogwalk")
        time.sleep(0.3)
        if zg_entry() or p.get_cvar("opendream.zerog_walk") not in ("false", "False", False):
            fails.append(f"{case}: a press with no choice from the game changed it: {zg_entry()}")
        verb("zgchoice", "zgchoice 1", 1)
        wait_for(lambda: zg_entry() == ["Zero-g pixel movement"], f"zero-g offered: entry {zg_entry()}, want unchecked and on")
        zg_pick(0)
        p.send("menupress", "opendream_zerogwalk")
        if wait_for(lambda: zg_entry() == ["Zero-g pixel movement ☑"], f"zero-g not checked by a press: {zg_entry()}"):
            zg_pick(1)
        p.send("menupress", "opendream_zerogwalk")
        wait_for(lambda: zg_entry() == ["Zero-g pixel movement"], f"zero-g not cleared by a press: {zg_entry()}")
        zg_pick(0)
        verb("zgset", "zgset 1", 1)
        if wait_for(lambda: zg_entry() == ["Zero-g pixel movement ☑"], f"the game's winset did not check zero-g: {zg_entry()}"):
            zg_pick(1)
        verb("zgset", "zgset 0", 0)
        wait_for(lambda: zg_entry() == ["Zero-g pixel movement"], f"the game's winset did not clear zero-g: {zg_entry()}")
        # On for the restart below (the user's pick is saved); offer taken back: gone, the server reads 0
        p.send("menupress", "opendream_zerogwalk")
        wait_for(lambda: zg_entry() == ["Zero-g pixel movement ☑"], f"zero-g not checked again: {zg_entry()}")
        verb("zgchoice", "zgchoice 0", 0)
        wait_for(lambda: not zg_entry(), f"zero-g offer taken back: entry {zg_entry()}")
        zg_pick(0)

        # PHYS-3: Pixel movement with gravity: its own entry, offer and pick; the zero-g pick is not changed by it
        def grav_entry():
            return option("Pixel movement with gravity")

        def grav_pick(want):
            events.unlink(missing_ok=True)
            p.command("gravpick")
            return wait_for(lambda: events.exists() and f"gravpick {want} mob {want} zg 0" in events.read_text("utf-8", "replace"),
                            f"server reads the gravity pick as {events.read_text('utf-8', 'replace').strip() if events.exists() else '?'}, want {want}")

        if grav_entry():
            fails.append(f"{case}: Pixel movement with gravity at start {grav_entry()}, want none")
        verb("gravchoice", "gravchoice 1", 1)
        wait_for(lambda: grav_entry() == ["Pixel movement with gravity"], f"gravity walk offered: entry {grav_entry()}")
        grav_pick(0)
        p.send("menupress", "opendream_gravwalk")
        if wait_for(lambda: grav_entry() == ["Pixel movement with gravity ☑"], f"gravity walk not checked by a press: {grav_entry()}"):
            grav_pick(1)
        p.send("menupress", "opendream_gravwalk")
        wait_for(lambda: grav_entry() == ["Pixel movement with gravity"], f"gravity walk not cleared by a press: {grav_entry()}")
        grav_pick(0)
        verb("gravchoice", "gravchoice 0", 0)
        wait_for(lambda: not grav_entry(), f"gravity offer taken back: entry {grav_entry()}")

        verb("namemenu", "named")
        wait_for(lambda: game_menu("My Station") and not game_menu(), f"the submenu renamed by a winset: {bar()[1].get('OpenDream')}")

        # On for the restart below: the picks are saved
        verb("lightplane", "lightplane 1", 1)
        p.send("menupress", "opendream_enginelight")
        wait_for(lambda: light_entry() == ["Engine lighting ☑"], "Engine lighting not checked again")
        p.send("menupress", "opendream_shuttlecam_world")
        camera(1)

        m = got_menu()
        for key, want_value in (("bugreport.name", "Report a bug..."), ("bugreport.type", "MENU"),
                                ("vsync.can-check", "true"), ("clipboard.is-checked", "true"),
                                ("chat.is-checked", "false"), ("screenshot.name", "Take screenshot")):
            if m.get(key) != want_value:
                fails.append(f"{case}: winget {key} gave {m.get(key)!r}, want {want_value!r}")
        listed = m.get("list", "")
        if not all(f"menu.{i}.name" in listed for i in ("opendream", "opendream_bugreport", "opendream_volume_50")) \
                or listed.count("opendream_screenshot") != 1:
            fails.append(f"{case}: winget menu.* lists {listed[:400]}")

        # The game changes entries; the user picks one
        verb("setmenu", "set menu")
        p.send("menupress", "opendream_bugreport_clipboard")
        shown, menus = bar()
        od = menus.get("OpenDream", [])
        top = [e.replace(" ☑", "") for e in od if not e.startswith("  ")]
        if top[:3] != ["VSync", "Report a bug...", "(off) Join again"] or "Debug>" in top:
            fails.append(f"{case}: after the game's winset: {top}, want VSync first, Reconnect renamed and off, no Debug")
        if "  Add the last chat lines ☑" not in od or "  Copy the files to the clipboard" not in od:
            fails.append(f"{case}: check marks after the game's and the user's change: {od}")
        if p.winget("opendream_bugreport_clipboard", "is-checked") != "false":
            fails.append(f"{case}: the user's pick did not clear the check mark")

        # The game removes the report entry: the key still makes a report
        p.set_cvar("opendream.bug_report_test", "true")
        p.set_cvar("opendream.bug_report_dir", slot_name("odmenureport"))
        verb("hidebugreport", "hid bugreport")
        if "Report a bug..." in str(bar()[1]):
            fails.append(f"{case}: the removed entry is still in the bar")
        made = p.send("bugreports")["made"]
        p.send("keycombo", "F12", "ctrl", "shift")
        wait_for(lambda: p.send("bugreports")["made"] > made, "Ctrl+Shift+F12 made no report with the entry removed")

        # MISC-47: tg's Toggle Fullscreen, then TGMC's
        for on in (1, 0):
            verb("fs_tg", f"fs_tg {on}", on)
            fs = p.send("fullscreen")
            if fs["fullscreen"] != bool(on) or fs["windowmode"] != 0 or not bar()[0]:
                fails.append(f"{case}: tg fullscreen {on}: client {fs}, menu bar {bar()[0]}")
        if p.winget("mainwindow", "is-fullscreen") != "false":
            fails.append(f"{case}: winget is-fullscreen after off: {p.winget('mainwindow', 'is-fullscreen')}")
        if "OpenDream>" in p.send("sysmenu")["items"]:
            fails.append(f"{case}: OpenDream in the title bar menu with the bar shown")
        verb("fs_tgmc", "fs_tgmc 1", 1)
        if not p.send("fullscreen")["fullscreen"] or bar()[0]:
            fails.append(f"{case}: TGMC fullscreen: {p.send('fullscreen')}, menu bar shown {bar()[0]} (menu= hides it)")
        # The bar is gone (menu=): the title bar menu has the entries; back with the bar
        sysmenu_has("  (off) Join again", "TGMC menu=: the title bar menu")
        verb("fs_tgmc", "fs_tgmc 0", 0)
        verb("menuback", "menu back")
        if p.send("fullscreen")["fullscreen"] or not bar()[0]:
            fails.append(f"{case}: TGMC fullscreen off and menu=menu: {p.send('fullscreen')}, bar {bar()[0]}")
        sysmenu_has("OpenDream>", "menu=menu: the title bar menu", present=False)

        # Restart, with a skin with no menu: no bar; the entries in opendream_menu; the user's pick kept, the game's not
        start("-D", "NOMENU")
        if bar()[0]:
            fails.append(f"{case}: a menu bar with a skin that has no menu: {bar()}")
        m = got_menu()
        if "opendream_menu" not in m.get("menus", "").split(";") or \
                "opendream_menu.opendream_reconnect.name=Reconnect" not in m.get("listhidden", ""):
            fails.append(f"{case}: no menu: menus {m.get('menus')!r}, opendream_menu.* {m.get('listhidden', '')[:300]}")
        if m.get("clipboard.is-checked") != "false" or m.get("chat.is-checked") != "false":
            fails.append(f"{case}: after a restart: clipboard {m.get('clipboard.is-checked')} (the user's pick, want "
                         f"false), chat {m.get('chat.is-checked')} (the game's, for the session: want false)")
        if not config.exists() or "bug_report_clipboard = false" not in config.read_text("utf-8"):
            fails.append(f"{case}: the test config file {config.name} does not have the user's pick")
        if not config.exists() or "engine_lighting = true" not in config.read_text("utf-8"):
            fails.append(f"{case}: the test config file {config.name} does not keep Engine lighting on")
        if p.get_cvar("opendream.engine_lighting") not in ("true", "True", True):
            fails.append(f"{case}: Engine lighting after a restart: {p.get_cvar('opendream.engine_lighting')!r}, want on")
        if "zerog_walk = true" not in (config.read_text("utf-8") if config.exists() else "") or \
                p.get_cvar("opendream.zerog_walk") not in ("true", "True", True):
            fails.append(f"{case}: Zero-g pixel movement not kept after a restart: {p.get_cvar('opendream.zerog_walk')!r}")

        if p.get_cvar("opendream.shuttle_camera") not in (1, "1"):
            fails.append(f"{case}: World up not kept after a restart: {p.get_cvar('opendream.shuttle_camera')!r}")

        # MISC-48 follow-up: no bar, so the title bar menu (BYOND: the window icon) has an OpenDream submenu with the
        # same elements: submenus, check marks as the cvars, handlers, the game's winset
        items = sysmenu_has("  Bug reports>", "no menu: the title bar menu")
        for want in ("OpenDream>", "  Report a bug...", "  Reconnect", "  -", "  Volume>", "    Mute ☑", "  Debug>",
                     "    Copy the files to the clipboard", "  Game>", "    Shuttle camera>", "      Ship up", "      World up ☑"):
            if want not in items:
                fails.append(f"{case}: no menu: title bar menu has no {want!r}: {items}")
        if any("Cast shadows" in i or "pixel movement" in i for i in items):
            fails.append(f"{case}: the title bar menu shows what this round doesn't have: {items}")
        verb("zgchoice", "zgchoice 1", 1)
        sysmenu_has("    Zero-g pixel movement ☑", "the skin's option once the game offers it")
        p.set_cvar("opendream.bug_report_clipboard", "true")
        sysmenu_has("    Copy the files to the clipboard ☑", "the check mark after the cvar was set")
        p.send("sysmenu_select", "Copy the files to the clipboard")
        sysmenu_has("    Copy the files to the clipboard", "the title bar entry's pick (check mark off)")
        if p.winget("opendream_bugreport_clipboard", "is-checked") != "false":
            fails.append(f"{case}: the title bar entry's pick did not reach the option")
        verb("setmenu", "set menu")
        items = sysmenu_has("  (off) Join again", "the game's winset in the title bar menu")
        top = [i.replace(" ☑", "") for i in items[items.index("OpenDream>") + 1:]
               if i.startswith("  ") and not i.startswith("   ")] if "OpenDream>" in items else []
        if top[:1] != ["  VSync"] or "  Debug>" in top:
            fails.append(f"{case}: title bar menu after the game's winset: {top}, want VSync first and no Debug")

        # Ctrl+Shift+F11: the dropdown at the window's top left (every OS; Linux has no title bar menu of ours)
        p.send("keycombo", "F11", "ctrl", "shift")
        pop = p.send("odpopup")
        if not pop["open"] or "(off) Join again" not in pop["entries"] or "Bug reports>" not in pop["entries"]:
            fails.append(f"{case}: Ctrl+Shift+F11 dropdown: {pop}")
        if p.send("odpopup", "close")["open"]:
            fails.append(f"{case}: the dropdown did not close")

        # UI-40: Linux and macOS have no title bar menu of ours: players there had no OpenDream menu to click. With no
        # title bar menu, a main window with no bar shows a bar with the OpenDream menu, and a click on it opens it.
        p.send("odpopup", "nosys")
        try:
            if wait_for(lambda: bar()[0] and list(bar()[1]) == ["OpenDream"], f"no title bar menu: bar {bar()}"):
                p.send("mouseat", "menubar:0", 8, 6, "left")
                wait_for(lambda: p.send("menubar").get("open"), "no title bar menu: a click on OpenDream opened nothing")
        finally:
            p.send("odpopup", "sys")
        wait_for(lambda: not bar()[0], "the title bar menu back: the bar stays")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        if old_env is None:
            os.environ.pop("ROBUST_CONFIG_FILE", None)
        else:
            os.environ["ROBUST_CONFIG_FILE"] = old_env
        odh("stop", "scene")  # the next case gets a client with the user's config again
        config.unlink(missing_ok=True)
        shutil.rmtree(reports, ignore_errors=True)
    return fails


def run_tgwalk(case, golden):
    """TG-3 (/tg/: movement feels stuttery; scenes/tgwalk -D ALTLATE). A mob (the eye) walks with /tg/'s step time and
    glide: a step each 3 ticks, glide_size 32 / 3. Every other step's tick burns 20 ms of CPU before the update goes
    out, so the steps come 130 and 170 ms apart, as on a busy /tg/ server (measured there: 100-210 ms). The client
    put an atom at the end of its glide when a new step came (a jump of the glide left: 4 px) and stood still when
    the glide ended before the next step (BYOND does the same). Now a step during a glide (or just after it) glides on
    from the drawn place and ends half a tick later. Probe track eye: per drawn frame the eye's place; a frame that
    moves 2.5 px more than the glide speed gives, or a frame with no move between steps, counts. Before: 8-14 in 3 s
    (jumps of 3.5-7.3 px, 3-7 still frames); after: 0-1."""
    p = Probe("odprobe")
    odh("scene", case, 480, 480, "--od-only", "--wait", 0, "-D", "ALTLATE", "--cvar", p.cvar)
    try:
        p.wait_ready()
        old = p.timeout
        p.timeout = 15
        reply = p.send("track", "-", 3000, "eye")
        p.timeout = old
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    rows = [r for r in reply["rows"] if r[5] is not None]
    drawn = [b for a, b in zip(rows, rows[1:]) if b[2] != a[2]]
    speed = 32 / 3 / 50  # px a ms
    snaps, still, frames, cur = [], 0, 0, 0
    steps = [i for i in range(1, len(drawn)) if abs(drawn[i][7] - drawn[i - 1][7]) > 0.001]
    if len(steps) < 12:
        return [f"{case}: the mob made {len(steps)} steps in 3 s (want 18 or more)"]
    for i in range(steps[0], steps[-1] + 1):  # the first step's frame only sets the direction
        a, b = drawn[i - 1], drawn[i]
        step_dir = 1 if b[7] > a[7] else -1 if b[7] < a[7] else 0
        if step_dir and step_dir != cur:
            cur = step_dir  # a turn: this frame is left out
            continue
        dt = b[0] - a[0]
        move = (b[3] - a[3]) * 32 * cur
        frames += 1
        if move > speed * dt + 2.5:
            snaps.append(round(move - speed * dt, 1))
        elif abs(move) < 0.05:
            still += 1
    print(f"  {case}: {len(steps)} steps, {frames} frames, jumps over the glide (px) {snaps[:10]}, still frames {still}")
    if len(snaps) + still > 3:
        return [f"{case}: TG-3 the walk was not even: {len(snaps)} frames jumped (px over the glide {snaps[:8]}), "
                f"{still} frames stood still, in {frames} frames (want 3 or fewer in all)"]
    return []


def run_ghostedge(case, golden):
    """TG-45 (/tg/: a ghost that moves fast sees black at the screen edge it just left; scenes/ghostedge). The eye
    mob steps a tile each tick with glide_size 32, as a /tg/ observer; the map is lit as /tg/ does (black backdrop
    on a multiply lighting plane, a white lighting object on each turf). The drawn eye glides up to 1.5 tiles
    behind its tile (more on a late tick), but the client took the tiles and their atoms for the eye's tile and one
    more tile: the trailing edge was black. It moves a square, all four ways in 2 s. Film: per frame the black
    columns and rows at the map's edges; probe status: frames whose view box reached past the tiles taken."""
    import numpy as np
    from PIL import Image
    p = Probe("odprobe")
    odh("scene", case, 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        # A client kept from the case before is ready before the mover's first step (1 s after login): the film
        # then had 0.6 s of a still map and too few frames kept
        if shuttle_cases.wait_log("ghostedge moving", 0, 10) is None:
            return [f"{case}: the mover did not start (no 'ghostedge moving' in the server log)"]
        s0 = p.send("status")
        r = p.framedump(120, 120)
        s1 = p.send("status")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]

    def edge(v):
        return next((i for i in range(len(v)) if not v[i]), len(v))
    widths, frames = [], 0
    for f in sorted((p.dir / "framedump").glob("*.png")):
        im = np.asarray(Image.open(f).convert("RGB"), dtype=np.int16)
        side = min(im.shape[:2])  # the square map, letterboxed in the window
        x0, y0 = (im.shape[1] - side) // 2, (im.shape[0] - side) // 2
        black = im[y0:y0 + side, x0:x0 + side].max(axis=2) < 12
        cols, rows = black.mean(axis=0) > 0.9, black.mean(axis=1) > 0.9  # all black
        frames += 1
        widths.append(max(edge(cols), edge(cols[::-1]), edge(rows), edge(rows[::-1])))
    if frames < 30:
        return [f"{case}: {frames} frames kept of 120 ({r}): the mover did not move?"]
    strips = [w for w in widths if w > 2]
    gaps = s1["edge_gap_frames"] - s0["edge_gap_frames"]
    print(f"  {case}: {frames} frames, {len(strips)} with a black edge strip, widest {max(widths)} px; view box past "
          f"the tiles in {gaps} of {s1['frames'] - s0['frames']} frames")
    fails = []
    if strips:
        fails.append(f"{case}: TG-45 {len(strips)} of {frames} frames had a black strip at an edge (widest "
                     f"{max(widths)} px, first {strips[:10]}); want none")
    if gaps:
        fails.append(f"{case}: TG-45 the view box reached past the tiles taken in {gaps} frames "
                     f"(most {s1['edge_gap_max_px']:.1f} px); want none")
    return fails


CASES = {"ghostedge": run_ghostedge, "tgwalk": run_tgwalk, "fpscap": run_fpscap, "holdframes": run_holdframes, "sharedparticles": run_sharedparticles, "hiddenbrowser": run_hiddenbrowser, "outlinelag": run_outlinelag, "holoscan": run_holoscan,
         "particlecolor": run_particlecolor, "xenofx": run_xenofx, "conqueror": run_conqueror, "debris": run_debris, "screech": run_screech, "radialblur": run_radialblur, "turfshake": run_turfshake, "slowball": run_slowball, "goonskin": run_goonskin, "promptclose": run_promptclose, "screentext": run_screentext, "radialanim": run_radialanim,
         "zoomnormal": run_zoomnormal, "popupplanes": run_popupplanes, "earlynav": run_earlynav, "badscreenloc": run_badscreenloc, "blurplane": run_blurplane, "turfoutline": run_turfoutline, "imageanim": run_imageanim,
         "soundcheck": run_soundcheck, "obcannon": run_obcannon, "uifocus": run_uifocus, "alerttext": run_alerttext, "wintitle": run_wintitle, "imageloc": run_imageloc, "animrestart": run_animrestart,
         "filteranim": run_filteranim, "screenrange": run_screenrange, "keynames": run_keynames, "relaunch": run_relaunch, "iframestore": run_iframestore, "playerpanel": run_playerpanel, "twoclients": run_twoclients, "bigjoin": run_bigjoin, "dblclick": run_dblclick,
         "decalflicker": run_decalflicker, "topdownmix": run_topdownmix, "hudflash": run_hudflash, "charpreview": run_charpreview, "browserclear": run_browserclear, "camfar": run_camfar, "visfar": run_visfar, "tguiscale": run_tguiscale, "browsersc": run_browsersc, "bigdoor": run_bigdoor, "tguifirst": run_tguifirst, "paintstall": run_paintstall, "browsericon": run_browsericon, "relog": run_relog, "tguiload": run_tguiload, "tguiloadslow": run_tguiload, "tguiwhite": run_tguiwhite, "slowtick": run_slowtick, "stallfile": run_stallfile, "gclog": run_gclog, "stategap": run_stategap, "healthlog": run_healthlog,
         "screen_layout": run_layout, "rscreuse": run_rscreuse, "maptext_hover": run_maptext_hover, "tgmacros": run_tgmacros, "tabchat": run_tabchat,"loginmob": run_loginmob, "verbusage": run_verbusage, "viewsight": run_viewsight, "inputkeys": run_inputkeys, "mousedown": run_mousedown, "lossorder": run_lossorder, "dragmove": run_dragmove, "moverate": run_moverate, "mouseflags": run_mouseflags,"visxy": run_visxy, "opaquekt": run_opaquekt, "xenohud": run_xenohud, "filterremove": run_filterremove, "stasisbed": run_stasisbed, "ripple": run_ripple, "rippleanim": run_rippleanim, "stasispatient": run_stasispatient, "rays": run_rays, "raysanim": run_raysanim, "findpage": run_findpage,
         "wheelradial": run_wheelradial, "movelag": run_movelag, "browsepopup": run_browsepopup, "newlooks": run_newlooks, "parallax": run_parallax, "transit": run_transit,
         "projectile": run_projectile, "projectileeven": run_projectileeven, "firesmoke": run_firesmoke, "pixelparallel": run_pixelparallel, "turfeye": run_turfeye, "floatlayers": run_floatlayers, "reconnect": run_reconnect,
         "turfflip": run_turfflip, "sidebounds": run_sidebounds, "sideoverlap": run_sideoverlap, "spancrowd": run_spancrowd, "zholes": run_zholes, "zcover": run_zcover, "planehold": run_planehold, "planeswap": run_planeswap, "animations": run_animations, "easing": run_easing, "ktturn": run_ktturn,
         "contextmenu": run_contextmenu, "eyepod": run_eyepod, "dragptr": run_dragptr, "menuclose": run_menuclose, "statusbubble": run_statusbubble, "sayfocus": run_sayfocus, "browsefocus": run_browsefocus, "sayfullscreen": run_sayfullscreen, "fsfit": run_fsfit, "relnav": run_relnav, "titlescreen": run_titlescreen, "promptfullscreen": run_promptfullscreen,
         "relayswap": run_relayswap, "relayorder": run_relayorder, "parallelstart": run_parallelstart, "newlookanim": run_newlookanim, "lostanim": run_lostanim, "visturf": run_visturf,
         "zsight": run_zsight, "skinbools": run_skinbools, "mappreview": run_mappreview, "podmenu": run_podmenu, "planescale": run_planescale, "planemargin": run_planemargin, "premultmask": run_premultmask, "tgparallax": run_tgparallax, "tgnightvis": run_tgnightvis, "visinherit": run_visinherit, "visshared": run_visshared, "thermals": run_thermals, "overrideimg": run_overrideimg, "eyesight": run_eyesight, "invisimage": run_invisimage,
         "goonlight": run_goonlight, "ktvis": run_ktvis, "rtshadow": run_rtshadow, "outlines": run_outlines, "bubberchat": run_bubberchat, "maptexticon": run_maptexticon, "fontcache": run_fontcache, "heightfx": run_heightfx, "ktshadow": run_ktshadow, "mugshot": run_mugshot,
         "clientpixel": run_clientpixel, "planetinv": run_planetinv, "seethrough": run_seethrough, "animstart": run_animstart, "animloop": run_animloop, "cmdbar": run_cmdbar,
         "menukeys": run_menukeys, "jitter": run_jitter, "mobswap": run_mobswap, "bodyswap": run_bodyswap, "coldrsc": run_coldrsc, "mapfont": run_mapfont,
         "preload": run_preload, "preloadbusy": run_preloadbusy, "preloadtotal": run_preloadtotal, "preloadslow": run_preloadslow, "preloadresume": run_preloadresume, "iconwait": run_iconwait,
         "coldglide": run_coldglide, "agentswap": run_agentswap, "madeicon": run_madeicon, "netstorm": run_netstorm, "stormdraw": run_stormdraw, "busycrowd": run_busycrowd, "rejoin": run_rejoin, "screendel": run_screendel, "bugreport": run_bugreport, "odmenu": run_odmenu, "connectaddr": run_connectaddr,
         "clientlog": run_clientlog, "mobdraw": run_mobdraw, "fontface": run_fontface, "boldtext": run_boldtext, "mapzoom": run_mapzoom, "playonce": run_playonce, "mirage": run_mirage, "kingbeam": run_kingbeam}


# Cases that get a new client, not one that was on another scene's server. slowball was here until MISC-13 was
# gone (its first glide after a change of server jumped a tile; the animate() came before its start look, as MISC-19).
# mapzoom: a client from another scene keeps the world icon size, so the skin icon-size read before it comes (a
# black map) does not show.
FRESH_CLIENT = {"mapzoom", "connectaddr"}


def run_soundstarve(case, golden):
    """TG-24 (/tg/ sound in space and muting not as BYOND). /tg/ keeps many sounds playing that are not heard:
    looping sound tokens out of range (SOUND_MUTE, each on its own numbered channel) and, in space, every sound at
    volume 0. OD gave each an OpenAL source and, past 224, dropped every new sound (Bubberstation release session:
    8500 dropped from 22:43 on). FMOD (BYOND) gives its voices to the sounds that are heard. scenes/soundstarve:
    230 looping silent sounds (muted, then volume 0 with x/z and environment 22), then a loud sound: it must play;
    then SOUND_UPDATE to volume 50 on channel 200 (with the file), 201 (no file) and 228 (with the file): each must
    play at gain 0.5. The probe log "sounds" (test clients are silent)."""
    p = Probe("odprobe")
    odh("scene", case, 320, 320, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        if p.send("sounds", "clear")["listener"].get("master_volume") != 0:
            return [f"{case}: the client is not silent (audio.mastervolume): not run"]

        def wait_log(test, secs=8):
            end = time.time() + secs
            while True:
                log = p.send("sounds")
                if test(log["sounds"]) or time.time() > end:
                    return log
                time.sleep(0.1)

        def last_play(sounds, ch):
            rows = [s for s in sounds if s["channel"] == ch and s["kind"] == "play"]
            return rows[-1] if rows else None

        for kind in ("mute", "zero"):
            p.command(f"fill 230 {kind}")
            wait_log(lambda s: sum(1 for x in s if x["kind"] == "play" and x["channel"] <= 230) >= 230)
            p.command("loud")
            log = wait_log(lambda s: last_play(s, 900) is not None)
            loud = last_play(log["sounds"], 900)
            gain = ((loud or {}).get("al") or {}).get("gain")
            # Gain as the client started the source: the engine gave a global sound gain 0 until its next audio tick
            # (30 Hz), so its first 0-33 ms played silent and a read in that time saw 0
            start_gain = ((loud or {}).get("al_start") or {}).get("gain")
            if not loud or loud["mode"] == "no_voice" or not gain:
                fails.append(f"{case} {kind}: the loud sound after 230 silent ones: mode {loud and loud['mode']}, "
                             f"gain {gain} (want it played)")
            elif start_gain is None or abs(start_gain - 1) > 0.01:
                fails.append(f"{case} {kind}: the loud sound starts at gain {start_gain} (want 1 at once; "
                             f"started {loud.get('start_ms')} ms)")
            p.command("unmute 200")
            p.command("unmutebare 201")
            p.command("unmute 228")
            time.sleep(0.3)  # the updates come in the next server tick; no log row marks the end of all three
            log = wait_log(lambda s: all(last_play(s, c) and (last_play(s, c).get("al") or {}).get("gain")
                                         for c in (200, 201, 228)), 3)
            for ch in (200, 201, 228):
                row = last_play(log["sounds"], ch)
                g = ((row or {}).get("al") or {}).get("gain")
                alive = bool(row and row.get("alive"))
                if not alive or g is None or abs(g - 0.5) > 0.01:
                    fails.append(f"{case} {kind}: channel {ch} after SOUND_UPDATE volume 50: alive {alive}, gain {g} "
                                 f"(mode {row and row['mode']})")
            print(f"  {case} {kind}: loud {loud and loud['mode']} gain {gain}; live {log.get('live_sources')} "
                  f"virtual {log.get('virtual_sounds')}")
            p.command("stopall")
            time.sleep(0.3)  # the stop reaches the client in the next tick; sources free a frame or two later
            p.send("sounds", "clear")
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    return fails


CASES["soundstarve"] = run_soundstarve


def run_movestate(case, golden):
    """TG-15 (Bubberstation drake borg: no walk animation). scenes/movestate: a mob with a body state and an overlay
    state, each with a movement version (movement = 1), steps each 0.6 s (0.2 s glide); an obj of a DMI whose
    movement state comes first. BYOND (golden/client_movestate.json, scenes/movestate/measure.py on a film): the
    movement states (animated) while gliding, the overlay's too, the normal ones at rest; the obj its normal state.
    OD dropped movement states (the first state of a name won): never the walk cycle, the obj in its movement state.
    240 frames dumped (about 1.5 s; the dump keeps changed frames, the measure weighs each by its time); BYOND
    shows the movement states 47 % of the time."""
    measure = scene_module("movestate", "measure")
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    try:
        p.wait_ready()
        p.framedump(240, 240)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    s = measure.summary(measure.measure(p.dir / "framedump"))
    print(f"  {case}: {s}")
    fails = []
    n = max(1, s["frames"])
    if s["move"] < 0.25 * n or s["rest"] < 0.25 * n:
        fails.append(f"{case}: movement states {s['move']} of {n} ms, normal {s['rest']} ms (BYOND 47 % / 53 %)")
    if s["both"] or s["move_ovl_y"] or s["rest_ovl_c"]:
        fails.append(f"{case}: body and overlay states differ: {s}")
    if s["move"] and not s["anim_b"]:
        fails.append(f"{case}: the movement state does not animate (no second frame)")
    if s["obj_w"] or s["obj_m"] < n * 0.9:
        fails.append(f"{case}: the obj whose movement state comes first: normal in {s['obj_m']}, movement in "
                     f"{s['obj_w']} of {n}")
    return fails


CASES["movestate"] = run_movestate
SOLO.add("movestate")


WINSIZE_WANT = [
    # BYOND 516 (scene linuxscale -D WINSIZE, map-only DreamSeeker): winset size moves and stretches the anchored
    # controls from their DMF places (mainwindow DMF 640x480).
    ("mainwindow", "800x600", "mainwindow 800x600 inner 800x600 map 0,0 480x480 out 480,0 320x480 input 0,480 800x120"),
    ("mainwindow", "700x500", "mainwindow 700x500 inner 700x500 map 0,0 420x400 out 420,0 280x400 input 0,400 700x100"),
    # Child window (DMF 320x200): not recorded on BYOND (a new skin window there takes the user's focus); same rule.
    ("child", "400x260", "child 400x260 inner 400x260 cout 0,0 400x130 cbrowser 0,130 400x130"),
]


def run_winsize(case, golden):
    """MISC-49: a winset of a window's size did not stretch its anchored controls. scenes/linuxscale, verb wsize
    winsets the size, then wingets the window and its controls. OD measured the anchors from the new size: the
    controls kept their DMF size (child 400x260: cout 320x100); the main window did not change size at all."""
    p = Probe("odprobe")
    odh("scene", "linuxscale", 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    events = SCENES / "linuxscale" / "events_od.txt"
    fails = []
    try:
        p.wait_ready()
        p.command("child")
        for win, size, want in WINSIZE_WANT:
            p.command(f"wsize {win} {size}")
            got, end = None, time.time() + 6
            while got is None and time.time() < end:
                for line in (events.read_text("utf-8") if events.exists() else "").splitlines():
                    if line.startswith(f"wsize {win} {size}: "):
                        got = line.split(": ", 1)[1].strip()
                time.sleep(0.1)
            if got != want:
                fails.append(f"{case}: {win} size {size}: got {got!r}, want {want!r}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


CASES["winsize"] = run_winsize

sys.path.insert(0, str(HERE))
import shuttle_cases  # noqa: E402
CASES["shuttleout"] = lambda case, golden: shuttle_cases.run_shuttleout(case, golden, odh, Probe, ProbeError)
CASES["shuttlehole"] = lambda case, golden: shuttle_cases.run_shuttlehole(case, golden, odh, Probe, ProbeError)
CASES["shuttleboard"] = lambda case, golden: shuttle_cases.run_shuttleboard(case, golden, odh, Probe, ProbeError)
CASES["shuttlefly"] = lambda case, golden: shuttle_cases.run_shuttlefly(case, golden, odh, Probe, ProbeError)
CASES["shuttledock"] = lambda case, golden: shuttle_cases.run_shuttledock(case, golden, odh, Probe, ProbeError)
CASES["shuttleheld"] = lambda case, golden: shuttle_cases.run_shuttleheld(case, golden, odh, Probe, ProbeError)
CASES["shuttlebounce"] = lambda case, golden: shuttle_cases.run_shuttlebounce(case, golden, odh, Probe, ProbeError)
CASES["shuttlecorner"] = lambda case, golden: shuttle_cases.run_shuttlecorner(case, golden, odh, Probe, ProbeError)
import height_cases  # noqa: E402
CASES["shuttleheight"] = lambda case, golden: height_cases.run_shuttleheight(case, golden, odh, Probe, ProbeError)
import shipsee_cases  # noqa: E402
CASES["shuttlesee"] = lambda case, golden: shipsee_cases.run_shuttlesee(case, golden, odh, Probe, ProbeError)
CASES["shuttlelabel"] = lambda case, golden: shipsee_cases.run_shuttlelabel(case, golden, odh, Probe, ProbeError)
CASES["shuttleseam"] = lambda case, golden: shipsee_cases.run_shuttleseam(case, golden, odh, Probe, ProbeError)
CASES["shuttlez"] = lambda case, golden: shipsee_cases.run_shuttlez(case, golden, odh, Probe, ProbeError)
CASES["shuttlez2"] = lambda case, golden: shipsee_cases.run_shuttlez2(case, golden, odh, Probe, ProbeError)
import camera_cases  # noqa: E402
CASES["shuttlecam"] = lambda case, golden: camera_cases.run_shuttlecam(case, golden, odh, Probe, ProbeError)
SOLO.add("shuttlecam")
SOLO.add("podmenu")
import walk_cases  # noqa: E402
CASES["shuttlewalk"] = lambda case, golden: walk_cases.run_shuttlewalk(case, golden, odh, Probe, ProbeError)
import heightturn_cases  # noqa: E402
CASES["heightturn"] = lambda case, golden: heightturn_cases.run_heightturn(case, golden, odh, Probe, ProbeError)
CASES["heightwear"] = lambda case, golden: heightturn_cases.run_heightwear(case, golden, odh, Probe, ProbeError)
CASES["emisturn"] = lambda case, golden: heightturn_cases.run_emisturn(case, golden, odh, Probe, ProbeError)
import smooth_cases  # noqa: E402
CASES["smoothrot"] = lambda case, golden: smooth_cases.run_smoothrot(case, golden, odh, Probe, ProbeError)
CASES["smoothturns"] = lambda case, golden: smooth_cases.run_smoothturns(case, golden, odh, Probe, ProbeError)
import perf_cases  # noqa: E402
CASES["perfdisplay"] = lambda case, golden: perf_cases.run_perfdisplay(case, golden, odh, Probe, ProbeError)
CASES["vsyncswap"] = lambda case, golden: perf_cases.run_vsyncswap(case, golden, odh, Probe, ProbeError)
import batch_cases  # noqa: E402
CASES["drawbatch"] = lambda case, golden: batch_cases.run_drawbatch(case, golden, odh, Probe, ProbeError)
CASES["coloratlas"] = lambda case, golden: batch_cases.run_coloratlas(case, golden, odh, Probe, ProbeError)
CASES["spritecache"] = lambda case, golden: batch_cases.run_spritecache(case, golden, odh, Probe, ProbeError,
                                                                         server_log)
CASES["hudcache"] = lambda case, golden: batch_cases.run_hudcache(case, golden, odh, Probe, ProbeError, server_log)
CASES["animcache"] = lambda case, golden: batch_cases.run_animcache(case, golden, odh, Probe, ProbeError)
CASES["turfcache"] = lambda case, golden: batch_cases.run_turfcache(case, golden, odh, Probe, ProbeError, server_log)
CASES["tilevis"] = lambda case, golden: batch_cases.run_tilevis(case, golden, odh, Probe, ProbeError, server_log)
CASES["rtstencil"] = run_rtstencil
import cache_cases  # noqa: E402
CASES["emptylists"] = lambda case, golden: cache_cases.run_emptylists(case, golden, odh, Probe, ProbeError)
CASES["hiddenlights"] = lambda case, golden: cache_cases.run_hiddenlights(case, golden, odh, Probe, ProbeError)
CASES["statememo"] = lambda case, golden: cache_cases.run_statememo(case, golden, odh, Probe, ProbeError)
CASES["parallelcollect"] = lambda case, golden: cache_cases.run_parallelcollect(case, golden, odh, Probe, ProbeError)
CASES["loopframes"] = lambda case, golden: cache_cases.run_loopframes(case, golden, odh, Probe, ProbeError)
CASES["keptlooks"] = lambda case, golden: cache_cases.run_keptlooks(case, golden, odh, Probe, ProbeError)
CASES["keptglide"] = lambda case, golden: cache_cases.run_keptglide(case, golden, odh, Probe, ProbeError)
import keptlist_cases  # noqa: E402
CASES["keptlist"] = lambda case, golden: keptlist_cases.run_keptlist(case, golden, odh, Probe, ProbeError, server_log)
CASES["keptlistside"] = lambda case, golden: keptlist_cases.run_keptlist(case, golden, odh, Probe, ProbeError, server_log,
                                                                         side=True)
CASES["keptlistcount"] = lambda case, golden: keptlist_cases.run_keptlistcount(case, golden, odh, Probe, ProbeError)
CASES["lazymouse"] = lambda case, golden: keptlist_cases.run_lazymouse(case, golden, odh, Probe, ProbeError, server_log)
CASES["changedrop"] = lambda case, golden: keptlist_cases.run_changedrop(case, golden, odh, Probe, ProbeError, server_log)
CASES["drawcuts"] = lambda case, golden: keptlist_cases.run_drawcuts(case, golden, odh, Probe, ProbeError, server_log)
import keptlight_cases  # noqa: E402
CASES["keptlight"] = lambda case, golden: keptlight_cases.run_keptlight(case, golden, odh, Probe, ProbeError, server_log)
CASES["keptlightcount"] = lambda case, golden: keptlight_cases.run_keptlightcount(case, golden, odh, Probe, ProbeError)
CASES["holdwalk"] = lambda case, golden: keptlight_cases.run_holdwalk(case, golden, odh, Probe, ProbeError, server_log)
CASES["holdeye"] = lambda case, golden: keptlight_cases.run_holdeye(case, golden, odh, Probe, ProbeError, server_log)
import holdanim_cases  # noqa: E402
CASES["holdanim"] = lambda case, golden: holdanim_cases.run_holdanim(case, golden, odh, Probe, ProbeError, server_log)
CASES["stepanim"] = lambda case, golden: holdanim_cases.run_stepanim(case, golden, odh, Probe, ProbeError, server_log)
import hitanim_cases  # noqa: E402
CASES["hitanim"] = lambda case, golden: hitanim_cases.run_hitanim(case, golden, odh, Probe, ProbeError, server_log)
CASES["hitsmooth"] = lambda case, golden: hitanim_cases.run_hitsmooth(case, golden, odh, Probe, ProbeError, server_log)
import target_cases  # noqa: E402
CASES["planefilters"] = lambda case, golden: target_cases.run_planefilters(case, golden, odh, Probe, ProbeError, server_log)
CASES["atomtargets"] = lambda case, golden: target_cases.run_atomtargets(case, golden, odh, Probe, ProbeError, server_log)
CASES["mastertint"] = lambda case, golden: target_cases.run_mastertint(case, golden, odh, Probe, ProbeError, server_log, grab_frames)
CASES["shaderboxes"] = lambda case, golden: cache_cases.run_shaderboxes(case, golden, odh, Probe, ProbeError)
CASES["alloccuts"] = lambda case, golden: cache_cases.run_alloccuts(case, golden, odh, Probe, ProbeError)
CASES["lookmarks"] = lambda case, golden: cache_cases.run_lookmarks(case, golden, odh, Probe, ProbeError)
import marks_cases  # noqa: E402
CASES["farmarks"] = lambda case, golden: marks_cases.run_farmarks(case, golden, odh, Probe, ProbeError, server_log)
import lightcut_cases  # noqa: E402
CASES["levelmemo"] = lambda case, golden: lightcut_cases.run_levelmemo(case, golden, odh, Probe, ProbeError, server_log)
CASES["lightholdfield"] = lambda case, golden: lightcut_cases.run_lightholdfield(case, golden, odh, Probe, ProbeError, server_log)
CASES["lightgather"] = lambda case, golden: lightcut_cases.run_lightgather(case, golden, odh, Probe, ProbeError, server_log)
import lightlookup_cases  # noqa: E402
CASES["lightlookup"] = lambda case, golden: lightlookup_cases.run_lightlookup(case, golden, odh, Probe, ProbeError, server_log)
CASES["lookorder"] = lambda case, golden: lightlookup_cases.run_lookorder(case, golden, odh, Probe, ProbeError, server_log)
import shiplaunch_cases  # noqa: E402
CASES["shiplaunch"] = lambda case, golden: shiplaunch_cases.run_shiplaunch(case, golden, odh, Probe, ProbeError, server_log)
CASES["shipfan"] = lambda case, golden: shiplaunch_cases.run_shipfan(case, golden, odh, Probe, ProbeError, server_log)
CASES["spacesight"] = lambda case, golden: shiplaunch_cases.run_spacesight(case, golden, odh, Probe, ProbeError, server_log)
import shipseams_cases  # noqa: E402
CASES["shipseams"] = lambda case, golden: shipseams_cases.run_shipseams(case, golden, odh, Probe, ProbeError)
import shipdraw_cases  # noqa: E402
CASES["shiphold"] = lambda case, golden: shipdraw_cases.run_shiphold(case, golden, odh, Probe, ProbeError)
CASES["shiplightkept"] = lambda case, golden: shipdraw_cases.run_shiplightkept(case, golden, odh, Probe, ProbeError)
CASES["shiplist"] = lambda case, golden: shipdraw_cases.run_shiplist(case, golden, odh, Probe, ProbeError)
CASES["shipjitter"] = lambda case, golden: shipdraw_cases.run_shipjitter(case, golden, odh, Probe, ProbeError)
CASES["shipbackdrop"] = lambda case, golden: shipdraw_cases.run_shipbackdrop(case, golden, odh, Probe, ProbeError)
import lightpace_cases  # noqa: E402
import throw_cases  # noqa: E402
CASES["throwspin"] = lambda case, golden: throw_cases.run_throwspin(case, golden, odh, Probe, ProbeError,
                                                                   lambda: OUT / "scene_od_client.log")
CASES["lightpace"] = lambda case, golden: lightpace_cases.run_lightpace(case, golden, odh, Probe, ProbeError,
                                                                       server_log)
import pvs_cases  # noqa: E402
import net_cases  # noqa: E402
import drag_cases  # noqa: E402
import pod_cases  # noqa: E402
CASES["podfall"] = lambda case, golden: pod_cases.run_podfall(case, golden, odh, Probe, ProbeError, server_log)
CASES["podhigh"] = lambda case, golden: pod_cases.run_podhigh(case, golden, odh, Probe, ProbeError, server_log)
import rsc_cases  # noqa: E402
CASES["rscfill"] = lambda case, golden: rsc_cases.run_rscfill(case, golden, odh, Probe, ProbeError, scene_state, SCENE_CVARS)
CASES["rscslow"] = lambda case, golden: rsc_cases.run_rscslow(case, golden, odh, Probe, ProbeError, scene_state, SCENE_CVARS)
import boomcost_cases  # noqa: E402
CASES["bigicons"] = lambda case, golden: boomcost_cases.run_bigicons(case, golden, odh, Probe, ProbeError,
                                                                     server_log)
CASES["lookchurn"] = lambda case, golden: boomcost_cases.run_lookchurn(case, golden, odh, Probe, ProbeError,
                                                                       server_log)
import isbanned_cases  # noqa: E402
CASES["isbanned"] = lambda case, golden: isbanned_cases.run_isbanned(case, golden, odh, Probe, ProbeError, server_log,
                                                                     scene_state)
import login_cases  # noqa: E402
CASES["login"] = lambda case, golden: login_cases.run_login(case, golden, Probe, ProbeError, server_log, scene_state)
CASES["loginpaused"] = lambda case, golden: login_cases.run_loginpaused(case, golden, Probe, ProbeError, server_log,
                                                                        scene_state)
CASES["bannedpaused"] = lambda case, golden: login_cases.run_bannedpaused(case, golden, Probe, ProbeError, server_log,
                                                                          scene_state)
CASES["loginhooks"] = lambda case, golden: login_cases.run_loginhooks(case, golden, Probe, ProbeError, server_log,
                                                                      scene_state)
CASES["loginwire"] = lambda case, golden: login_cases.run_loginwire(case, golden, Probe, ProbeError, server_log,
                                                                    scene_state)
CASES["loginoff"] = lambda case, golden: login_cases.run_loginoff(case, golden, Probe, ProbeError, server_log,
                                                                  scene_state)
import boomspike_cases  # noqa: E402
CASES["soundburst"] = lambda case, golden: boomspike_cases.run_soundburst(case, golden, odh, Probe, ProbeError,
                                                                          server_log)
CASES["glideburst"] = lambda case, golden: boomspike_cases.run_glideburst(case, golden, odh, Probe, ProbeError,
                                                                          server_log)
import reboot_cases  # noqa: E402
CASES["noconsole"] = lambda case, golden: reboot_cases.run_noconsole(case, golden, odh, Probe, ProbeError,
                                                                     server_log, scene_state)
CASES["reboot"] = lambda case, golden: reboot_cases.run_reboot(case, golden, odh, Probe, ProbeError, server_log,
                                                               scene_state)
CASES["rebootstop"] = lambda case, golden: reboot_cases.run_rebootstop(case, golden, odh, Probe, ProbeError,
                                                                       server_log, scene_state)
CASES["watchdogstop"] = lambda case, golden: reboot_cases.run_watchdogstop(case, golden, odh, Probe, ProbeError,
                                                                           server_log, scene_state)
CASES["sleepoffline"] = lambda case, golden: reboot_cases.run_sleepoffline(case, golden, server_log)
CASES["dragclick"] = lambda case, golden: drag_cases.run_dragclick(case, golden, odh, Probe, ProbeError, server_log)
CASES["heldaim"] = lambda case, golden: drag_cases.run_heldaim(case, golden, odh, Probe, ProbeError, SCENES)
import key_cases  # noqa: E402
CASES["keylayout"] = lambda case, golden: key_cases.run_keylayout(case, golden, odh, Probe, ProbeError, server_log)
import hudgap_cases  # noqa: E402
CASES["rwhudgap"] = lambda case, golden: hudgap_cases.run_rwhudgap(case, golden, odh, Probe, ProbeError)
CASES["cursorhot"] = lambda case, golden: hudgap_cases.run_cursorhot(case, golden, odh, Probe, ProbeError)
CASES["viewvalue"] = lambda case, golden: hudgap_cases.run_viewvalue(case, golden, odh, Probe, ProbeError)
import popup_cases  # noqa: E402
CASES["caminvis"] = lambda case, golden: popup_cases.run_caminvis(case, golden, odh, Probe, ProbeError)
CASES["saybar"] = lambda case, golden: popup_cases.run_saybar(case, golden, odh, Probe, ProbeError)
CASES["titlebar"] = lambda case, golden: popup_cases.run_titlebar(case, golden, odh, Probe, ProbeError, scene_state)
import hudimage_cases  # noqa: E402
CASES["hudimages"] = lambda case, golden: hudimage_cases.run_hudimages(case, golden, odh, Probe, ProbeError)
CASES["watcheye"] = lambda case, golden: hudimage_cases.run_watcheye(case, golden, odh, Probe, ProbeError)
CASES["sendbuf"] = lambda case, golden: net_cases.run_sendbuf(case, golden, odh, Probe, ProbeError, server_log)
CASES["pvschurn"] = lambda case, golden: pvs_cases.run_pvschurn(case, golden, odh, Probe, ProbeError, server_log)
CASES["lossyenter"] = lambda case, golden: pvs_cases.run_lossyenter(case, golden, odh, Probe, ProbeError)
import zup_cases  # noqa: E402
CASES["zup"] = lambda case, golden: zup_cases.run_zup(case, golden, odh, Probe, ProbeError, server_log)
CASES["keptsort"] = lambda case, golden: batch_cases.run_keptsort(case, golden, odh, Probe, ProbeError, server_log)
CASES["cachejumps"] = lambda case, golden: batch_cases.run_cachejumps(
    case, golden, odh, Probe, ProbeError, server_log, lambda: scene_state().get("scene_od_port"))
CASES["idlebrowser"] = lambda case, golden: batch_cases.run_idlebrowser(case, golden, odh, Probe, ProbeError)
CASES["mapgarbage"] = lambda case, golden: batch_cases.run_mapgarbage(case, golden, odh, Probe, ProbeError)
import sight_cases  # noqa: E402
CASES["shuttlesight"] = lambda case, golden: sight_cases.run_shuttlesight(case, golden, odh, Probe, ProbeError)
CASES["raysight"] = lambda case, golden: sight_cases.run_raysight(case, golden, odh, Probe, ProbeError)
CASES["driftsight"] = lambda case, golden: sight_cases.run_driftsight(case, golden, odh, Probe, ProbeError)
CASES["driftdash"] = lambda case, golden: sight_cases.run_driftdash(case, golden, odh, Probe, ProbeError)
CASES["sightpicture"] = lambda case, golden: sight_cases.run_sightpicture(case, golden, odh, Probe, ProbeError)
CASES["sightwobble"] = lambda case, golden: sight_cases.run_sightwobble(
    case, golden, odh, Probe, ProbeError, tuple(c for c in os.environ.get("ODH_SIGHT_CVARS", "").split() if c))[0]
import lines_cases  # noqa: E402
CASES["shuttlelines"] = lambda case, golden: lines_cases.run_shuttlelines(case, golden, odh, Probe, ProbeError)
import remote_cases  # noqa: E402
CASES["remotelate"] = lambda case, golden: remote_cases.run_remotelate(case, golden, odh, Probe, ProbeError)
SOLO.add("remotelate")
import beam_cases  # noqa: E402
CASES["beamdupes"] = lambda case, golden: beam_cases.run_beamdupes(case, golden, odh, Probe, ProbeError, server_log)
import area_cases  # noqa: E402
CASES["areaweather"] = lambda case, golden: area_cases.run_areaweather(case, golden, odh, Probe, ProbeError)
import panelpaint_cases  # noqa: E402
CASES["panelpaint"] = lambda case, golden: panelpaint_cases.run_panelpaint(case, golden, odh, Probe, ProbeError)
import cefthread_cases  # noqa: E402
CASES["cefthread"] = lambda case, golden: cefthread_cases.run_cefthread(case, golden, odh, Probe, ProbeError,
                                                                        server_log, scene_state)
CASES["cefquit"] = lambda case, golden: cefthread_cases.run_cefquit(case, golden, odh, Probe, ProbeError,
                                                                    server_log, scene_state)
import windpi_cases  # noqa: E402
CASES["windpi"] = lambda case, golden: windpi_cases.run_windpi(case, golden, odh, Probe, ProbeError)
CASES["listresize"] = lambda case, golden: windpi_cases.run_listresize(case, golden, odh, Probe, ProbeError)
import paint_cases  # noqa: E402
CASES["hslleak"] = lambda case, golden: paint_cases.run_hslleak(case, golden, odh, Probe, ProbeError)
import bloom_cases  # noqa: E402
import light_cases  # noqa: E402
CASES["enginelight"] = lambda case, golden: light_cases.run_enginelight(case, golden, odh, Probe, ProbeError)
CASES["lightship"] = lambda case, golden: light_cases.run_lightship(case, golden, odh, Probe, ProbeError)
CASES["dynlight"] = lambda case, golden: light_cases.run_dynlight(case, golden, odh, Probe, ProbeError)
import flash_cases  # noqa: E402
CASES["shuttleflash"] = lambda case, golden: flash_cases.run_shuttleflash(case, golden, odh, Probe, ProbeError)
import drift_cases  # noqa: E402
CASES["driftfilm"] = lambda case, golden: drift_cases.run_driftfilm(case, golden, odh, Probe, ProbeError)
CASES["lightseam"] = lambda case, golden: light_cases.run_lightseam(case, golden, odh, Probe, ProbeError)
CASES["lightdock"] = lambda case, golden: light_cases.run_lightdock(case, golden, odh, Probe, ProbeError)
CASES["lightheld"] = lambda case, golden: light_cases.run_lightheld(case, golden, odh, Probe, ProbeError)
CASES["lightlaunch"] = lambda case, golden: light_cases.run_lightlaunch(case, golden, odh, Probe, ProbeError, server_log)
CASES["lightlook"] = lambda case, golden: light_cases.run_lightlook(case, golden, odh, Probe, ProbeError)
CASES["lightsmall"] = lambda case, golden: light_cases.run_lightsmall(case, golden, odh, Probe, ProbeError)
CASES["bloom"] = lambda case, golden: bloom_cases.run_bloom(case, golden, odh)
CASES["lampship"] = lambda case, golden: light_cases.run_lampship(case, golden, odh, Probe, ProbeError)
CASES["lampsize"] = lambda case, golden: light_cases.run_lampsize(case, golden, odh, Probe, ProbeError)
CASES["lightedges"] = lambda case, golden: light_cases.run_lightedges(case, golden, odh, Probe, ProbeError)
CASES["lightrooms"] = lambda case, golden: light_cases.run_lightrooms(case, golden, odh, Probe, ProbeError)
CASES["lightwalls"] = lambda case, golden: light_cases.run_lightwalls(case, golden, odh, Probe, ProbeError)
CASES["driftship"] = lambda case, golden: drift_cases.run_driftship(case, golden, odh, Probe, ProbeError)
import driftlag_cases  # noqa: E402
CASES["driftlag"] = lambda case, golden: driftlag_cases.run_driftlag(case, golden, odh, Probe, ProbeError)
import fov_cases  # noqa: E402
CASES["fovglide"] = lambda case, golden: fov_cases.run_fovglide(case, golden, odh, Probe, ProbeError)
CASES["fovworldup"] = lambda case, golden: fov_cases.run_fovworldup(case, golden, odh, Probe, ProbeError)
CASES["fovlevels"] = lambda case, golden: fov_cases.run_fovlevels(case, golden, odh, Probe, ProbeError)
import bake_cases  # noqa: E402
CASES["turfbake"] = lambda case, golden: bake_cases.run_turfbake(case, golden, odh, Probe, ProbeError)
CASES["turfbakecount"] = lambda case, golden: bake_cases.run_turfbakecount(case, golden, odh, Probe, ProbeError)
import click_cases  # noqa: E402
CASES["xenoclick"] = lambda case, golden: click_cases.run_xenoclick(case, golden, odh, Probe, ProbeError)
CASES["lyingclick"] = lambda case, golden: click_cases.run_lyingclick(case, golden, odh, Probe, ProbeError)
CASES["verbrange"] = lambda case, golden: click_cases.run_verbrange(case, golden, odh, Probe, ProbeError)
CASES["menuparts"] = lambda case, golden: click_cases.run_grid(case, golden, odh, Probe, ProbeError)
CASES["menugroups"] = CASES["menuparts"]
CASES["chatclick"] = CASES["menuparts"]
CASES["menuplace"] = CASES["menuparts"]
CASES["chatlook"] = lambda case, golden: click_cases.run_chatlook(case, golden, odh, Probe, ProbeError)
CASES["humanclick"] = lambda case, golden: click_cases.run_grid(case, golden, odh, Probe, ProbeError, (544, 352))
import memory_cases  # noqa: E402
CASES["memtools"] = lambda case, golden: memory_cases.run_memtools(case, golden, odh, Probe, ProbeError, server_log)
import state_cases  # noqa: E402
CASES["stateguard"] = lambda case, golden: state_cases.run_stateguard(case, golden, odh, Probe, ProbeError)
import tooltip_cases  # noqa: E402
CASES["tooltip"] = lambda case, golden: tooltip_cases.run_tooltip(case, golden, odh, Probe, ProbeError)
CASES["zlight"] = lambda case, golden: fov_cases.run_zlight(case, golden, odh, Probe, ProbeError)
CASES["fovfeather"] = lambda case, golden: fov_cases.run_fovfeather(case, golden, odh, Probe, ProbeError)
CASES["sightlean"] = lambda case, golden: fov_cases.run_sightlean(case, golden, odh, Probe, ProbeError)
CASES["sightxray"] = lambda case, golden: fov_cases.run_sightxray(case, golden, odh, Probe, ProbeError)
CASES["shipsmooth"] = lambda case, golden: fov_cases.run_shipsmooth(case, golden, odh, Probe, ProbeError)
import sightlevel_cases  # noqa: E402
CASES["losblack"] = lambda case, golden: sightlevel_cases.run_losblack(case, golden, odh, Probe, ProbeError)
CASES["loshides"] = lambda case, golden: sightlevel_cases.run_loshides(case, golden, odh, Probe, ProbeError)
CASES["lospops"] = lambda case, golden: sightlevel_cases.run_lospops(case, golden, odh, Probe, ProbeError)
import sightshape_cases  # noqa: E402
CASES["losshape"] = lambda case, golden: sightshape_cases.run_losshape(case, golden, odh, Probe, ProbeError)
CASES["loswindows"] = lambda case, golden: sightshape_cases.run_loswindows(case, golden, odh, Probe, ProbeError)
CASES["losround"] = lambda case, golden: sightshape_cases.run_losround(case, golden, odh, Probe, ProbeError)
CASES["losslivers"] = lambda case, golden: sightshape_cases.run_losslivers(case, golden, odh, Probe, ProbeError)
CASES["losedge"] = lambda case, golden: sightshape_cases.run_losedge(case, golden, odh, Probe, ProbeError)
CASES["windowgap"] = lambda case, golden: fov_cases.run_windowgap(case, golden, odh, Probe, ProbeError)
import lightfx_cases  # noqa: E402
CASES["lightfx"] = lambda case, golden: lightfx_cases.run_lightfx(case, golden, odh, Probe, ProbeError)
import walkhitch_cases  # noqa: E402
CASES["walkhitch"] = lambda case, golden: walkhitch_cases.run_walkhitch(case, golden, odh, Probe, ProbeError)
CASES["diagwalk"] = lambda case, golden: walkhitch_cases.run_diagwalk(case, golden, odh, Probe, ProbeError)
CASES["restpush"] = lambda case, golden: walkhitch_cases.run_restpush(case, golden, odh, Probe, ProbeError)
import stepwalk_cases  # noqa: E402
CASES["stepwalk"] = lambda case, golden: stepwalk_cases.run_stepwalk(case, golden, odh, Probe, ProbeError)
import filepick_cases  # noqa: E402
CASES["filepick"] = lambda case, golden: filepick_cases.run_filepick(case, golden, odh, Probe, ProbeError)
import anim_cases  # noqa: E402
CASES["moveonly"] = lambda case, golden: anim_cases.run_moveonly(case, golden, odh, Probe, ProbeError)
SOLO.add("moveonly")
CASES["animlook"] = lambda case, golden: anim_cases.run_animlook(case, golden, odh, Probe, ProbeError)
SOLO.add("animlook")
CASES["rtanim"] = lambda case, golden: anim_cases.run_rtanim(case, golden, odh, Probe, ProbeError)
SOLO.add("rtanim")
CASES["statusmarquee"] = lambda case, golden: anim_cases.run_statusmarquee(case, golden, odh, Probe, ProbeError)
SOLO.add("statusmarquee")


def _cap_sleep(case, golden):
    """harness_check capcut: a case that hangs in a child process"""
    subprocess.run([sys.executable, "-I", "-c", "import time; time.sleep(600)"])


def _cap_quick(case, golden):
    return []


def _cap_tree(case, golden):
    """harness_check killrun: a child, a detached child, and that one's child; their PIDs into ODH_CAP_TREE"""
    import safestart
    safestart.take_lock("captree")
    nap = [sys.executable, "-I", "-c", "import time; time.sleep(600)"]
    more = ("import os, subprocess, sys, time\n"
            f"p = subprocess.Popen({nap!r})\n"
            "open(os.environ['ODH_CAP_TREE'], 'a').write(f'{os.getpid()} {p.pid} ')\ntime.sleep(600)")
    p = subprocess.Popen(nap)
    with open(os.environ["ODH_CAP_TREE"], "a") as f:
        f.write(f"{p.pid} ")
    subprocess.Popen([sys.executable, "-I", "-c", more],
                     creationflags=subprocess.CREATE_NEW_PROCESS_GROUP | subprocess.DETACHED_PROCESS)
    time.sleep(600)


def _cap_bad(case, golden):
    raise SystemExit("as odh.py's own failures")


def _cap_flaky(case, golden):
    """Fails the first time, passes after"""
    mark = Path(os.environ["ODH_CAP_TREE"] + f".{case}")
    if mark.exists():
        return []
    mark.write_text("", "utf-8")
    return [f"{case}: first run"]


# Only for harness_check capcut, killrun and suitecount, never in the suite
SELFTEST = os.environ.get("ODH_CAP_SELFTEST") == "1"
if SELFTEST:
    CASES.clear()
    CASES.update(capquick=_cap_quick, capsleep=_cap_sleep, capafter=_cap_quick, captree=_cap_tree, capbad=_cap_bad,
                 capflaky=_cap_flaky, caplimit=_cap_flaky)


# --shards: cases with a limit on time, frames or frame rate. One that fails beside the other shards and passes alone is
# no failure (it is counted and named)
TIMED = SOLO | {"driftfilm", "driftlag", "driftship", "walkhitch", "diagwalk", "restpush", "stepwalk", "shuttlewalk", "glideburst",
                "turfbakecount", "perfdisplay", "soundburst", "lookchurn", "outlinelag", "madeicon",
                "netstorm", "cefthread", "idlebrowser", "lossyenter", "moverate", "coldrsc",
                # frames of one step on a link that loses 1% of its packets
                "coldglide"}
# --shards: run after the parallel phase, one at a time
QUIET = {"glideburst", "soundburst",  # start one busy process per core, which slows every other shard
         "turfbakecount", "perfdisplay", "fpscap", "soundcheck", "movelag"}  # limits close to what a loaded PC gives
if SELFTEST:
    TIMED, QUIET = {"caplimit"}, {"capafter", "capsleep"}
# --shards: kept in one shard. The mobswap cases write and delete the same 16 files in the shared RscCache
# (screendel loads them there too: iconwait in another shard found them warm).
SHARD_GROUPS = [{"coldrsc", "iconwait", "preload", "preloadbusy", "preloadtotal", "preloadslow", "preloadresume",
                 "mobswap", "bodyswap", "agentswap", "screendel"}]


def select_cases(a):
    """--cat A,B / --changed [BASE] / --cats / --list: (case names in suite order, or None to stop; exit code)"""
    import case_select
    import shards
    times = shards.load_times()
    if "--cats" in a:
        print("\n".join(case_select.describe(CASES, times, shards.DEFAULT_SECS)))
        return None, 0
    values = {a[i + 1] for i, x in enumerate(a[:-1]) if x in ("--shards", "--slots", "--cat")}
    i = a.index("--changed") if "--changed" in a else -1
    base = a[i + 1] if 0 <= i < len(a) - 1 and not a[i + 1].startswith("--") and a[i + 1] not in CASES else None
    if base:
        values.add(base)
    names = [x for x in a if not x.startswith("--") and x not in values]
    unknown = [x for x in names if x not in CASES]
    if unknown:
        print(f"unknown case(s): {' '.join(unknown)}")
        return None, 2
    if "--cat" not in a and "--changed" not in a:
        return names or list(CASES), 0
    faults = [f for f in case_select.check(CASES) if "matches no file" not in f]
    if faults:
        print("category table faults (harness_check categories):\n  " + "\n  ".join(faults))
        return None, 2
    picked, why = set(names), [f"named: {' '.join(names)}"] if names else []
    if "--cat" in a:
        wanted = set(a[a.index("--cat") + 1].split(","))
        bad = wanted - set(case_select.categories.CATEGORIES)
        if bad:
            print(f"unknown categories: {' '.join(sorted(bad))} (--cats lists them)")
            return None, 2
        got = case_select.by_cat(CASES, wanted)
        picked.update(got)
        why.append(f"--cat {','.join(sorted(wanted))}: {len(got)} cases")
    if "--changed" in a:
        base = base or case_select.default_base()
        got, report, full = case_select.by_change(CASES, base)
        picked.update(got)
        why += report
        if full:
            why.append("WARNING: a change has no mapping or touches the engine, compiler or harness core: run the "
                       "full suite (client.py --shards auto) before a merge")
    smoke = case_select.by_cat(CASES, {"smoke"})
    picked.update(smoke)
    why.append(f"smoke: {' '.join(smoke)}")
    out = [c for c in CASES if c in picked]
    cats = sorted({k for c in out for k in case_select.cats_of(c)})
    secs = sum(times.get(c, shards.DEFAULT_SECS) for c in out)
    print("\n".join(why))
    print(f"selected {len(out)} of {len(CASES)} cases (categories touched: {' '.join(cats)}), about {secs / 60:.1f} "
          f"min on one slot: {' '.join(out)}", flush=True)
    return (None if "--list" in a else out), 0


def main(a):
    golden = "--golden" in a
    if "--queue" in a:  # one shard of shards.py: its cases come one by one
        import shards
        names, code = shards.take_cases(a[a.index("--queue") + 1], os.environ["ODH_SLOT"]), 0
    else:
        names, code = select_cases(a)
    if names is None:
        return code
    if "--shards" not in a and ports.problem():
        print(ports.problem())
        return 1
    if "--shards" in a:
        import safestart
        safestart.take_lock(f"client.py on slot {os.environ.get('ODH_SLOT', '0')}")
    cap = runcap.start("client.py", names if isinstance(names, list) else [], quiet="--shards" in a)
    if "--shards" in a and not golden:
        import shards
        return shards.run(a, names, QUIET, TIMED, SHARD_GROUPS)
    failed = ran = 0
    timing = "--timing" in a
    total, subtotal = {}, {}
    t_all = time.time()
    # --no-prestart: each server starts when its case asks (as before; to compare)
    if not golden and "--no-prestart" not in a:
        try:
            RUN["plan"] = json.loads(PLAN_FILE.read_text("utf-8"))
        except (OSError, ValueError):
            pass
    try:
        names = iter(names)
        after = next(names, None)
        while after:
            name, after = after, next(names, None)
            ran += 1
            if RUN["prestart"]:
                RUN["prestart"].wait(60)  # its state is written before the next scene starts
                RUN["prestart"] = None
            RUN.update(case=name, next=after, first=True)
            cap.case(name)
            t0 = time.time()
            TIMES.clear()
            SUBTIMES.clear()
            LINES.clear()
            try:
                if name in FRESH_CLIENT:
                    odh("stop", "scene")
                fails = CASES[name](name, golden) or []  # a case with no return passed
            except (Exception, SystemExit) as e:  # noqa: BLE001 - report and go on with the next case
                tb = e.__traceback__
                while tb and tb.tb_next:
                    tb = tb.tb_next
                at = f" at {Path(tb.tb_frame.f_code.co_filename).name}:{tb.tb_lineno}" if tb else ""
                text = str(e)
                if len(text) > 1600:
                    text = f"{text[:300]} ... {text[-1300:]}"
                fails = [f"{name}: {type(e).__name__}: {text}{at}"]
            if os.environ.get("CACHE_VERIFY"):
                fails += cache_verify_result(name)
            if os.environ.get("PLANE_VERIFY"):
                fails += plane_verify_result(name)
            if os.environ.get("PARALLEL_COLLECT"):
                fails += parallel_verify_result(name)
            if os.environ.get("KEPT_LIST"):
                fails += kept_list_result(name)
            if os.environ.get("KEPT_LIGHT"):
                fails += kept_light_result(name)
            dt = time.time() - t0
            print(f"{'FAIL' if fails else 'PASS'} {name} ({dt:.0f}s)")
            for f in fails:
                print("  " + f)
            sys.stdout.flush()
            cap.done(name, not fails, dt)
            if timing:
                print(timing_line(dt), flush=True)
                for k, v in TIMES.items():
                    total[k] = total.get(k, 0) + v
                for k, v in SUBTIMES.items():
                    subtotal[k] = subtotal.get(k, 0) + v
                total["all"] = total.get("all", 0) + dt
            failed += bool(fails)
    finally:
        RUN["case"] = None
        if RUN["prestart"]:
            RUN["prestart"].wait(60)
        try:
            odh("stop", "scene")
        except RuntimeError:
            pass
        if not golden:
            try:
                plan = json.loads(PLAN_FILE.read_text("utf-8"))
            except (OSError, ValueError):
                plan = {}
            PLAN_FILE.write_text(json.dumps({**plan, **RUN["new_plan"]}, indent=0), "utf-8")
    if timing:
        rest = total.get("all", 0) - sum(v for k, v in total.items() if k != "all")
        print("TIMING TOTAL " + ", ".join(f"{k} {v:.0f}" for k, v in sorted(total.items(), key=lambda kv: -kv[1]))
              + f", other {rest:.0f}")
        print("TIMING PARTS " + ", ".join(f"{k} {v:.0f}" for k, v in sorted(subtotal.items(), key=lambda kv: -kv[1])))
    if not golden and not os.environ.get("ODH_SHARD_CHILD"):  # case times for --shards balance
        import shards
        shards.save_times({n: round(s, 1) for n, (_ok, s) in cap.results.items()})
    print(f"{ran - failed}/{ran} pass ({time.time() - t_all:.0f}s)")
    cap.finish()
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
