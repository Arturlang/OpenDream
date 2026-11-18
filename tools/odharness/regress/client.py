"""Client regression tests: map layout and mouse input on the OD client, with no real mouse and no window focus.

    python -I client.py [case ...] [--golden]

Cases run a scene (scenes/<name>) with odh.py. Layout cases find each solid-colour screen object in the OD
screenshot and compare its place, in tiles from the marker object, with golden/client_<case>.json (measured on
BYOND with --golden). Input cases drive the OD client through the test probe (probe.py) and read the server log.
"""
import json, re, subprocess, sys, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = Path(__file__).resolve().parent
ODH = HERE.parent / "odh.py"
OUT = HERE.parent / "out"
sys.path.insert(0, str(HERE.parent))
from probe import Probe, ProbeError  # noqa: E402

TOLERANCE = 0.1  # tiles


def odh(*args):
    r = subprocess.run([sys.executable, "-I", str(ODH), *map(str, args)], capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    if r.returncode:
        raise RuntimeError(f"odh {' '.join(map(str, args))} failed:\n{r.stdout[-1500:]}{r.stderr[-1500:]}")
    return r.stdout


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
        odh("scene", case, 900, 700, "--od-only")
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


# --- input -------------------------------------------------------------------------------------------------

def run_maptext_hover(case, golden):
    """An opaque screen icon with maptext: every point of the icon picks it, and a hover with no click before it
    calls MouseEntered(). Broke on OD: the mouse map used the maptext texture (TGMC lobby buttons hovered only on
    their letters), and a map sent no hover before its first click."""
    p = Probe("odprobe")
    odh("scene", "maptext_hover", 900, 700, "--od-only", "--cvar", p.cvar)
    log = OUT / "scene_od_server.log"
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
    did not register it, and sent no key release: TGMC kept every key held and the mob stopped moving."""
    events = HERE.parent / "scenes" / case / "events_od.txt"
    odh("scene", case, 640, 480, "--od-only", "--wait", 3)
    odh("hold", "od", "D", 300, "--scene")
    deadline = time.time() + 3
    text = ""
    while time.time() < deadline:
        text = events.read_text("utf-8", "replace") if events.exists() else ""
        if "up D" in text:
            break
        time.sleep(0.1)
    fails = []
    if "down D" not in text:
        fails.append(f"{case}: no KeyDown for D")
    if "up D held=[]" not in text:
        fails.append(f"{case}: no KeyUp for D (key stays held)")
    client_log = (OUT / "scene_od_client.log").read_text("utf-8", "replace")
    fails += [f"{case}: {ln.strip()[:150]}" for ln in client_log.splitlines() if "Invalid keybind" in ln]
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


def run_inputkeys(case, golden):
    """Keys in input() and alert() popups: Enter, Esc, arrows, typed letters (scenes/inputkeys/drive.py), compared
    with what BYOND returned (golden/client_inputkeys.json). OD had no Esc, no arrows and no typing in lists, no
    keys at all in alerts, and Enter did nothing in a message box. Needs the popups in the foreground."""
    drive = HERE.parent / "scenes" / case / "drive.py"
    (HERE.parent / "scenes" / case / "steps.txt").unlink(missing_ok=True)
    if golden:
        odh("scene", case, 500, 400, "--by-only", "--wait", 1)
        r = subprocess.run([sys.executable, "-I", str(drive), "by"], capture_output=True, text=True, encoding="utf-8")
        odh("stop", "scene")
        got = {m.group(1): m.group(2) for m in re.finditer(r"^\s*(\d+) .* -> (.*?)\s*$", r.stdout, re.M)}
        (HERE / "golden" / f"client_{case}.json").write_text(json.dumps(got, indent=1), "utf-8")
    want = json.loads((HERE / "golden" / f"client_{case}.json").read_text("utf-8"))
    odh("scene", case, 500, 400, "--od-only", "--wait", 1, "--cvar", "opendream.test_prompt_dir=odprompt")
    r = subprocess.run([sys.executable, "-I", str(drive), "od"], capture_output=True, text=True, encoding="utf-8")
    lines = {m.group(1): m.group(0).strip() for m in re.finditer(r"^\s*(\d+) .* -> (.*?)\s*$", r.stdout, re.M)}
    got = {n: re.search(r" -> (.*?)\s*$", ln).group(1) for n, ln in lines.items()}
    fails = [f"{case}: {lines.get(n, n + ' missing')} (BYOND {w})" for n, w in want.items() if got.get(n) != w]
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


def run_turfflip(case, golden):
    """A turf that gets a new look every tick stays drawn, and so do the tiles behind it. The client hid a turf whose
    new appearance had not come yet, and the view algorithm then hid the tiles behind it: TGMC lighting changes
    turf underlays, so shooting flashed black tiles. 40 screen dumps; every one must have all 25 floors and the
    changing underlay."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 2, "--cvar", p.cvar)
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
    lighting plate, plane 20). 1500 frames over several body swaps; every frame must have the plane master."""
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 3, "--cvar", p.cvar)
    try:
        p.wait_ready()
        r = p.framewatch(1500)
    except ProbeError as e:
        return [f"{case}: probe: {e}"]
    if r["not_drawn"] or r["no_plane_master"]:
        return [f"{case}: {r['no_plane_master']} frames without the plane master, {r['not_drawn']} not drawn; "
                f"runs {r['runs'][:12]}"]
    return []


CASES = {"screen_layout": run_layout, "maptext_hover": run_maptext_hover, "tgmacros": run_tgmacros,
         "loginmob": run_loginmob, "inputkeys": run_inputkeys, "mousedown": run_mousedown,
         "floatlayers": run_floatlayers, "turfflip": run_turfflip,
         "planeswap": run_planeswap}


def main(a):
    golden = "--golden" in a
    names = [x for x in a if not x.startswith("--")] or list(CASES)
    failed = 0
    try:
        for name in names:
            t0 = time.time()
            try:
                fails = CASES[name](name, golden)
            except Exception as e:  # noqa: BLE001 - report and go on with the next case
                fails = [f"{name}: {type(e).__name__}: {str(e)[:300]}"]
            print(f"{'FAIL' if fails else 'PASS'} {name} ({time.time() - t0:.0f}s)")
            for f in fails:
                print("  " + f)
            failed += bool(fails)
    finally:
        try:
            odh("stop", "scene")
        except RuntimeError:
            pass
    print(f"{len(names) - failed}/{len(names)} pass")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
