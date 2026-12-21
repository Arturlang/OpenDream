"""RW's borderless maximized main window, the grown map in it and clicks on it (scenes/rwhudgap)."""
import json, re, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
GROWN = (640, 480)  # the 15x15 view grown 5 tiles left for the 640x480 HUD frame
FULL = (960, 540)   # the probe client's stand-in for the whole monitor


def _pair(text, key):
    """WxH of key= in a winget line (OD writes view-size as W,H)"""
    m = re.search(key + r"=(\d+)(?:x|,|%2c)(\d+)", text)
    return (int(m.group(1)), int(m.group(2))) if m else None


def _same_click(got, want):
    """Same atom and params; pixel parts (icon-x/y, screen-loc :px) may differ by 2 (other map scale)"""
    gname, _, gparams = got.partition(" icon-x")
    wname, _, wparams = want.partition(" icon-x")
    if gname != wname:
        return False
    g = dict(kv.split("=", 1) for kv in ("icon-x" + gparams).split(";"))
    w = dict(kv.split("=", 1) for kv in ("icon-x" + wparams).split(";"))
    if g.keys() != w.keys():
        return False
    for k in w:
        if k in ("icon-x", "icon-y"):
            if abs(int(g[k]) - int(w[k])) > 2:
                return False
        elif k == "screen-loc":
            for ga, wa in zip(g[k].split(","), w[k].split(",")):
                gt, gp = ga.split(":")
                wt, wp = wa.split(":")
                if gt != wt or abs(int(gp) - int(wp)) > 2:
                    return False
        elif g[k] != w[k]:
            return False
    return True


def run_viewvalue(case, golden, odh, Probe, ProbeError):
    """RW sets client.view = "15x15" and reads it back (getviewsize). BYOND gives the text as it was set (a square one
    too) and a runtime error "invalid view size" for "7", null or "15X15", leaving the view as it was. OD gave 7 for
    every square text and took null as the world's view. The scene's lines must equal golden/client_viewvalue.txt
    (BYOND, hidden desktop: E:/ToolData/AI-tools/opendream/rwhud/by_hidden.py)."""
    want = [l for l in (HERE / "golden" / f"client_{case}.txt").read_text("utf-8").splitlines() if l.strip()]
    events = HERE.parent / "scenes" / case / "events_od.txt"
    events.unlink(missing_ok=True)
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    end = time.time() + 15
    got = []
    while time.time() < end:
        got = [l for l in (events.read_text("utf-8", "replace") if events.exists() else "").splitlines() if l.strip()]
        if got and got[-1] == "done":
            break
        time.sleep(0.1)
    fails = [f"{case}: line {i + 1}: {g!r}, BYOND {w!r}" for i, (g, w) in enumerate(zip(got, want)) if g != w]
    if len(got) != len(want):
        fails.append(f"{case}: {len(got)} lines, BYOND {len(want)}")
    return fails


def run_cursorhot(case, golden, odh, Probe, ProbeError):
    """RW's pointers (client.mouse_pointer_icon) are 64x64 with the tip drawn in the middle and no hotspot line. BYOND
    puts the hotspot of such an icon in its middle and takes a DMI hotspot line as pixels from the top left. OD put
    it at the bottom-left pixel (0, 63), so every click and hover landed 32 px left of and 31 px below the tip: on
    the map and the HUD. Want each icon's hotspot as BYOND's (golden/client_cursorhot.json, read from DreamSeeker's
    cursor)."""
    want = json.loads((HERE / "golden" / f"client_{case}.json").read_text("utf-8"))["hotspots"]
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        for verb, (wx, wy) in want.items():
            p.command(verb)
            # The pointer is made when its icon has come: wait for BYOND's value, else report the last one
            got, end = None, time.time() + 5
            while time.time() < end and got != f"{wx},{wy}":
                got = p.send("clientinfo").get("cursor_hotspot")
                time.sleep(0.05)
            print(f"  {case}: {verb}: hotspot {got}, BYOND {wx},{wy}")
            if got != f"{wx},{wy}":
                fails.append(f"{case}: {verb}: pointer hotspot {got}, BYOND {wx},{wy}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_rwhudgap(case, golden, odh, Probe, ProbeError):
    """RW's login sets mainwindow is-maximized=false;can-resize=false;titlebar=false, then is-maximized=true: BYOND
    covers the whole monitor (inner-size 2560x1440, map pane 1738x1440, the 20x15 grown map fitted in it). OD ignored
    is-maximized and titlebar, so the window kept its skin size, with other bands round the map than BYOND's. A probe
    client cannot cover the monitor: with opendream.test_fullscreen_size its window takes that size instead. Want: the
    window at that size, the map pane the whole height and BYOND's share of the width, the map fitted, and clicks on
    screen objects (in the panel off the view and in the view) and turfs as BYOND's (golden/client_rwhudgap.json);
    then the windowed winsets give the old size back."""
    want = json.loads((HERE / "golden" / f"client_{case}.json").read_text("utf-8"))
    p = Probe("odprobe")
    events = HERE.parent / "scenes" / case / "events_od.txt"
    odh("scene", case, 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def text():
        return events.read_text("utf-8", "replace") if events.exists() else ""

    def new_line(before, start, secs=5):
        end = time.time() + secs
        while time.time() < end:
            now = text()
            lines = [l for l in now[before:].splitlines() if l.startswith(start)]
            if lines:
                return lines[-1]
            time.sleep(0.05)
        return None

    try:
        p.wait_ready()
        p.set_cvar("opendream.test_fullscreen_delay", "0")
        p.set_cvar("opendream.test_fullscreen_size", f"{FULL[0]}x{FULL[1]}")  # a scene client is reused
        windowed = p.winget("mainwindow", "inner-size")
        before = len(text())
        p.command("fullscreen")
        sizes = new_line(before, "sizes ")
        if sizes is None:
            return [f"{case}: no sizes line after the fullscreen winsets"]
        print(f"  {case}: after RW's winsets: {sizes}")
        mappart = sizes.split("|")[-1]
        inner, mapsize, view = _pair(sizes, "inner-size"), _pair(mappart, " size"), _pair(mappart, "view-size")
        by_map = _pair(want["sizes"].split("|")[-1], " size")
        by_inner = _pair(want["sizes"], "inner-size")
        if inner != FULL:
            fails.append(f"{case}: inner-size {inner} after is-maximized=true with titlebar=false, want {FULL} "
                         f"(BYOND covers the monitor: {by_inner})")
        if mapsize is None or view is None:
            return fails + [f"{case}: no map size in {sizes!r}"]
        if not re.search(r"view-size=\d+x\d+", mappart):
            fails.append(f"{case}: view-size written {mappart.strip()!r}, BYOND writes WxH ({want['sizes']})")
        mw, mh = mapsize
        share, by_share = mw / FULL[0], by_map[0] / by_inner[0]
        if mh != FULL[1] or abs(share - by_share) > 0.01:
            fails.append(f"{case}: map pane {mw}x{mh}, want the window's height {FULL[1]} and {by_share:.3f} of its "
                         f"width (BYOND {by_map[0]}x{by_map[1]})")
        scale = min(mw / GROWN[0], mh / GROWN[1])
        fit = (round(GROWN[0] * scale), round(GROWN[1] * scale))
        if abs(view[0] - fit[0]) > 1 or abs(view[1] - fit[1]) > 1:
            fails.append(f"{case}: view-size {view}, want the grown map fitted: {fit}")
        ox, oy = (mw - GROWN[0] * scale) / 2, (mh - GROWN[1] * scale) / 2
        for px, py, line in want["points"]:
            before = len(text())
            cx, cy = ox + px * scale, oy + py * scale
            p.send("mouseat", "map", f"{cx:.1f}", f"{cy:.1f}", "left")
            got = new_line(before, "click ")
            got = got.removeprefix("click ") if got else None
            if got is None or not _same_click(got, line):
                fails.append(f"{case}: click at render {px},{py} (control {cx:.0f},{cy:.0f}): {got!r}, BYOND {line!r}")
        before = len(text())
        p.command("windowed")
        back = new_line(before, "sizes ")
        if back is None or _pair(back, "inner-size") == FULL:
            fails.append(f"{case}: after the windowed winsets: {back!r}, want the window back from {FULL} "
                         f"(it was {windowed})")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.set_cvar("opendream.test_fullscreen_size", "")
        except ProbeError:
            pass
    return fails
