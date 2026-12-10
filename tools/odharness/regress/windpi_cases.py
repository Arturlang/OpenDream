"""Client case windpi (scenes/windpi, MISC-52): window geometry at display scales 1, 1.5 (and 1.25, 2 with
WINDPI_SCALES=1,1.25,1.5,2). BYOND 516 takes winset/winget pos and size and browse() size in display pixels; pages
see devicePixelRatio = the display scale and send CSS px times it (tgui drag.ts). The scale is simulated with the
client cvar display.uiScale (OD's UI scale; on a real monitor it comes from the display scale). No real input: the
page runs tgui's geometry code with synthetic mouse events, the native title drag gets its pointer from the probe.
"""
import json
import os
import time
from pathlib import Path

from probe import slot_name


def _wait_r(p, ctl, timeout=6.0):
    end = time.time() + timeout
    r = "busy"
    while time.time() < end:
        r = p.js_eval(ctl, "R")
        if r and r != "busy":
            return dict(x.split("=", 1) for x in r.split(";") if "=" in x)
        time.sleep(0.1)
    return {"timeout": r}


def _popup(p, name):
    for pop in p.popups():
        if pop["name"] == name:
            return pop
    return None


def _wait_page(p, ctl, timeout=10.0):
    end = time.time() + timeout
    while time.time() < end:
        try:
            if p.js_eval(ctl, "typeof tgOpen", 2) == "function":
                return True
        except Exception:
            pass
        time.sleep(0.1)
    return False


def _near(a, b, tol=2):
    return all(abs(x - y) <= tol for x, y in zip(a, b))


def _tg_drag(p, ctl, place, s, start, move, steps=4):
    """tgui's drag of its own window: the pointer goes from start by move (px). Each mouse event's clientX/Y comes
    from the window's real place (place(): its page's top left, px), as CEF gives it; the page sends winset pos.
    Gives (trail of places, last place)."""
    p.send("js", ctl, "tgDragStart({:.3f},{:.3f})".format(*[(a - b) / s for a, b in zip(start, place())]))
    end = time.time() + 3
    while p.js_eval(ctl, "R") != "started" and time.time() < end:
        time.sleep(0.05)
    trail = []
    for i in range(1, steps + 1):
        pointer = (start[0] + move[0] * i / steps, start[1] + move[1] * i / steps)
        before = place()
        p.js_eval(ctl, "tgDragMove({:.3f},{:.3f})".format(*[(a - b) / s for a, b in zip(pointer, before)]))
        end = time.time() + 0.5
        while place() == before and time.time() < end:  # the move lands in a frame or two
            time.sleep(0.03)
        trail.append(place())
    return trail, place()


def scale_run(p, case, s, fails, table):
    p.set_cvar("display.uiScale", s)
    time.sleep(0.2)
    p.command("tgopen")
    if not _wait_page(p, "tgwin"):
        fails.append(f"{case} {s}: tgwin page did not load")
        return
    # Open: tgui centres a 400x300 CSS px window on the "screen" (the game window here)
    p.send("js", "tgwin", "tgOpen(400,300)")
    r = _wait_r(p, "tgwin")
    pop = _popup(p, "tgwin")
    room = (pop["room_w"], pop["room_h"])
    want_w, want_h = min(round(400 * s), room[0]), min(round(300 * s), room[1])  # tgui keeps it in the screen
    want_x, want_y = (room[0] - want_w) // 2, (room[1] - want_h) // 2
    got = (pop["x"], pop["y"], pop["w"], pop["h"])
    table.append((s, "tgui open (pos, size px)", f"{r.get('pos')} {r.get('size')}", f"{got[0]},{got[1]} {got[2]}x{got[3]}",
                  f"{want_x},{want_y} {want_w}x{want_h}"))
    if not _near(got, (want_x, want_y, want_w, want_h)):
        fails.append(f"{case} {s}: tgui open at {got}, want {(want_x, want_y, want_w, want_h)} (page: {r})")
    want_inner = f"{round(want_w / s)}x{round(want_h / s)}"
    inner, end = None, time.time() + 2
    while time.time() < end and inner != want_inner:
        inner = p.js_eval("tgwin", "innerWidth+'x'+innerHeight")
        time.sleep(0.05)
    if inner != want_inner or r.get("dpr") != r.get("pr"):
        fails.append(f"{case} {s}: page {inner} CSS px dpr {r.get('dpr')} (at load {r.get('pr')}), want {want_inner}")
    wg = (p.winget("tgwin", "pos"), p.winget("tgwin", "size"))
    table.append((s, "winget pos, size", "", f"{wg[0]} {wg[1]}", f"{got[0]},{got[1]} {got[2]}x{got[3]}"))
    if wg != (f"{got[0]},{got[1]}", f"{got[2]}x{got[3]}"):
        fails.append(f"{case} {s}: winget tgwin pos/size {wg}, want the window's {got}")
    # tgui's own drag (as tgui-say does): the pointer moves 120,60 px from a point on the window
    def pop_place():
        pp = _popup(p, "tgwin")
        return pp["x"], pp["y"]
    trail, dragged = _tg_drag(p, "tgwin", pop_place, s, (got[0] + 50, got[1] + 10), (120, 60))
    table.append((s, "tgui drag +120,+60", "", f"{dragged[0]},{dragged[1]}", f"{got[0] + 120},{got[1] + 60}"))
    if not _near(dragged, (got[0] + 120, got[1] + 60)):
        fails.append(f"{case} {s}: tgui drag by 120,60 from {got[:2]}: window at {dragged} (trail {trail})")
    pop = _popup(p, "tgwin")
    # tgui's resize from the corner: +60,+40 px
    base = (pop["w"], pop["h"])
    p.send("js", "tgwin", "tgResize(60,40)")
    r = _wait_r(p, "tgwin")
    pop = _popup(p, "tgwin")
    table.append((s, "tgui resize +60,+40", r.get("asked", ""), f"{pop['w']}x{pop['h']}", f"{base[0] + 61}x{base[1] + 41}"))
    if not _near((pop["w"], pop["h"]), (base[0] + 61, base[1] + 41)):
        fails.append(f"{case} {s}: tgui resize +60,+40 from {base}: {pop['w']}x{pop['h']} (asked {r.get('asked')})")
    # The native title drag (OD's own, from the pointer)
    x0, y0 = pop["x"], pop["y"]
    p.send("mousepos", x0 + 40, y0 + 8)
    p.send("js", "tgwin", "(new Image()).src='byond://oddrag?e=start'")
    time.sleep(0.3)
    p.send("mousepos", x0 + 40 - 90, y0 + 8 + 50)
    time.sleep(0.3)
    p.send("js", "tgwin", "(new Image()).src='byond://oddrag?e=end'")
    p.send("mousepos", "off")
    time.sleep(0.2)
    pop = _popup(p, "tgwin")
    table.append((s, "native drag -90,+50", "", f"{pop['x']},{pop['y']}", f"{x0 - 90},{y0 + 50}"))
    if not _near((pop["x"], pop["y"]), (x0 - 90, y0 + 50)):
        fails.append(f"{case} {s}: native drag by -90,50 from {x0},{y0}: at {pop['x']},{pop['y']}")
    # tgui stores the place at the end of a drag; it opens there next time
    stored, end = "", time.time() + 2
    while not stored and time.time() < end:
        stored = p.js_eval("tgwin", "STORED")
        time.sleep(0.05)
    table.append((s, "place tgui stored after the drag", "", stored, f"{pop['x']},{pop['y']}"))
    if not stored or not _near([int(v) for v in stored.split(",")], (pop["x"], pop["y"])):
        fails.append(f"{case} {s}: after the native drag tgui stored the place {stored!r}, want {pop['x']},{pop['y']}")
    # Open again at a remembered place (tgui's stored geometry, display px)
    p.send("js", "tgwin", "tgOpen(200,150,[60,70])")
    r = _wait_r(p, "tgwin")
    pop = _popup(p, "tgwin")
    table.append((s, "tgui reopen at stored 60,70", r.get("pos", ""), f"{pop['x']},{pop['y']}", "60,70"))
    if not _near((pop["x"], pop["y"]), (60, 70)):
        fails.append(f"{case} {s}: tgui reopen at stored 60,70: at {pop['x']},{pop['y']} (page {r})")
    p.command('.winset "tgwin.is-visible=false"')
    # A plain browse() popup with size=400x300: display px on BYOND
    p.command('plainpop "400x300"')
    _wait_page(p, "plain")
    end = time.time() + 3
    while time.time() < end and not ((pop := _popup(p, "plain")) and pop["w"] > 0):
        time.sleep(0.1)
    sz = tuple(round(float(v)) for v in p.js_eval("plain", "innerWidth*devicePixelRatio+'x'+innerHeight*devicePixelRatio").split("x"))
    table.append((s, "browse size=400x300", "", f"{sz[0]}x{sz[1]}", "400x300"))
    if not _near(sz, (400, 300)):
        fails.append(f"{case} {s}: browse size=400x300: page area {sz[0]}x{sz[1]} px, want 400x300")
    p.command("plainclose")  # closed: the next browse() takes its size again
    # winget dpi (tg: window_scaling, sizes of its browse() windows) is the page's devicePixelRatio
    p.send("js", "tgwin", "(window.__d=null,window.__dc=function(v){window.__d=v.dpi},"
                          "location.href='byond://winget?property=dpi&callback=__dc')")
    dpi, end = None, time.time() + 3
    while dpi in (None, "null") and time.time() < end:
        dpi = p.js_eval("tgwin", "window.__d")
        time.sleep(0.05)
    dpr = p.js_eval("tgwin", "devicePixelRatio")
    table.append((s, "winget dpi, page dpr", "", f"{dpi} {dpr}", f"{s:g} {s:g}"))
    if dpi is None or abs(float(dpi) - s) > 0.01 or abs(float(dpr) - s) > 0.01:
        fails.append(f"{case} {s}: winget dpi {dpi}, page devicePixelRatio {dpr}, want both {s:g}")


def _skin_os(p):
    """OS size (px) of the shown OS window that is not the main one"""
    shown = [w for w in p.send("oswindows")["windows"] if w["id"] != 1 and w["visible"]]
    return shown[0]["size"] if len(shown) == 1 else None


def _wait_os(p, want, timeout=3.0):
    got, end = None, time.time() + timeout
    while time.time() < end:
        got = _skin_os(p)
        if got == want:
            break
        time.sleep(0.05)
    return got


def skin_run(p, case, s, fails, table, first):
    """A skin window (an OS window): its size in display px as BYOND (skin 300x200, DM and page winsets), winget"""
    p.set_cvar("display.uiScale", s)
    p.command("skinshow")
    if not _wait_page(p, "skinwin.sbrowser"):
        fails.append(f"{case} {s}: skinwin page did not load")
        return
    # The skin's size only at the first show: a window shown again keeps its size
    checks = [("skin size 300x200", None, "300x200")] if first else []
    checks += [("DM winset size=360x240", lambda: p.command('dmset "skinwin" "size=360x240"'), "360x240"),
              ("page winset size 231x30 * dpr", lambda: p.send("js", "skinwin.sbrowser",
                  "winset({size: Math.round(231*devicePixelRatio)+'x'+Math.round(30*devicePixelRatio)})"),
               f"{int(231 * s + 0.5)}x{int(30 * s + 0.5)}")]  # JS Math.round
    for label, act, want in checks:
        if act:
            act()
        got = _wait_os(p, want)
        wg, end = None, time.time() + 1  # the contents are laid out at the new size in the next frame
        while wg != want and time.time() < end:
            wg = p.winget("skinwin", "size")
            time.sleep(0.05)
        table.append((s, label, "", f"OS {got}, winget {wg}", f"{want}"))
        if got != want or wg != want:
            fails.append(f"{case} {s}: skin window {label}: OS window {got} px, winget size {wg}, want {want}")
    # Place: DM winset pos (desktop px), winget pos, then tgui's drag (tgui-say drags its window so) by 120,60
    main_w = [w for w in p.send("oswindows")["windows"] if w["id"] == 1][0]
    main_pos = [int(v) for v in main_w["pos"].split(",")]
    if first:  # a new window opens centred on the main window
        ms = [int(v) for v in main_w["size"].split("x")]
        sw = [w for w in p.send("oswindows")["windows"] if w["id"] != 1 and w["visible"]][0]
        got = tuple(int(v) for v in sw["pos"].split(","))
        want = (main_pos[0] + (ms[0] - 300) // 2, main_pos[1] + (ms[1] - 200) // 2)
        table.append((s, "skin window opens at", "", f"{got}", f"{want} (centre of main)"))
        if not _near(got, want, 3):
            fails.append(f"{case} {s}: skin window opened at {got}, want the main window's centre {want}")
    want = (main_pos[0] + 40, main_pos[1] + 30)
    p.command(f'dmset "skinwin" "pos={want[0]},{want[1]}"')
    got, end = None, time.time() + 2
    while got != want and time.time() < end:
        got = tuple(int(v) for v in [w for w in p.send("oswindows")["windows"] if w["id"] != 1 and w["visible"]][0]["pos"].split(","))
        time.sleep(0.05)
    wg = p.winget("skinwin", "pos")
    table.append((s, "DM winset pos", "", f"OS {got}, winget {wg}", f"{want}"))
    if got != want or wg != f"{want[0]},{want[1]}":
        fails.append(f"{case} {s}: skin window pos={want}: OS window at {got}, winget pos {wg}")
    def os_place():
        w = [w for w in p.send("oswindows")["windows"] if w["id"] != 1 and w["visible"]][0]
        return tuple(int(v) for v in w["pos"].split(","))
    trail, got = _tg_drag(p, "skinwin.sbrowser", os_place, s, (want[0] + 20, want[1] + 10), (120, 60))
    table.append((s, "tgui drag skin window +120,+60", "", f"{got}", f"{(want[0] + 120, want[1] + 60)}"))
    if not _near(got, (want[0] + 120, want[1] + 60)):
        fails.append(f"{case} {s}: tgui drag of the skin window by 120,60 from {want}: at {got} (trail {trail})")
    p.command('dmset "skinwin" "is-visible=false"')
    main = [w for w in p.send("oswindows")["windows"] if w["id"] == 1][0]["size"]
    wg = p.winget("mainwindow", "size")
    table.append((s, "winget mainwindow size", "", wg, main))
    if wg != main:
        fails.append(f"{case} {s}: winget mainwindow size {wg}, want the window's {main} px")


def _prompts(prompt_dir):
    try:
        return json.loads((prompt_dir / "prompts.json").read_text("utf-8")).get("prompts", [])
    except (OSError, ValueError):
        return []


def run_listresize(case, golden, odh, Probe, ProbeError):
    """MISC-53 ("resizing a list input only resizes the border, not the contents"), scenes/windpi at UI scale 1.5
    and 1. BYOND's input() in list (OD's own prompt window): the OS window made 120x90 px bigger, as by an edge
    drag; the list and the buttons must follow. OD kept the contents at the old size and place. A resizable
    browse() popup (as a TGUI list input) resized by its edge: its page must fill it."""
    p = Probe("odprobe")
    prompt_dir = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / slot_name("odprompt")
    odh("scene", "windpi", 700, 500, "--od-only", "--wait", 0, "--cvar", p.cvar,
        "--cvar", f"opendream.test_prompt_dir={slot_name('odprompt')}")
    fails = []
    try:
        p.wait_ready()
        for s in (1.5, 1.0):
            p.set_cvar("display.uiScale", s)
            p.command("listin")
            q, end = None, time.time() + 5
            while q is None and time.time() < end:
                q = next((x for x in _prompts(prompt_dir) if x.get("title") == "L"), None)
                time.sleep(0.05)
            if q is None:
                fails.append(f"{case} {s}: no list prompt")
                continue
            cw, ch = q["client"]
            ctl = {c[0] + c[1]: c[2:6] for c in q["controls"]}
            lst, ok = ctl["ListBox"], ctl["ButtonOK"]
            (prompt_dir / "answer.txt").write_text(f"{q['id']}\tresize\t{cw + 120}x{ch + 90}\n", "utf-8")
            got, end = q, time.time() + 3
            while time.time() < end:
                got = next((x for x in _prompts(prompt_dir) if x.get("id") == q["id"]), q)
                c2 = {c[0] + c[1]: c[2:6] for c in got["controls"]}
                if got["client"] == [cw + 120, ch + 90] and c2["ListBox"][2] != lst[2]:
                    break
                time.sleep(0.05)
            c2 = {c[0] + c[1]: c[2:6] for c in got["controls"]}
            want_list = [lst[2] + 120, lst[3] + 90]
            print(f"  listresize {s}: client {cw}x{ch} -> {got['client']}, list {lst[2]}x{lst[3]} -> "
                  f"{c2['ListBox'][2]}x{c2['ListBox'][3]}, OK y {ok[1]} -> {c2['ButtonOK'][1]}")
            if not _near(c2["ListBox"][2:4], want_list, 3) or not _near([c2["ButtonOK"][1]], [ok[1] + 90], 3):
                fails.append(f"{case} {s}: list prompt resized {cw}x{ch} -> {got['client']} px: list "
                             f"{c2['ListBox'][2]}x{c2['ListBox'][3]} (want {want_list[0]}x{want_list[1]}), OK at y "
                             f"{c2['ButtonOK'][1]} (want {ok[1] + 90})")
            (prompt_dir / "answer.txt").write_text(f"{q['id']}\tpress\tCancel\n", "utf-8")
            # A resizable popup resized by its edge
            p.command("rpop")
            _wait_page(p, "rpop")
            pop, end = None, time.time() + 3
            while time.time() < end and not ((pop := _popup(p, "rpop")) and pop["w"] > 0 and p.js_eval("rpop", "innerWidth") != "0"):
                time.sleep(0.05)
            p.send("popupresize", "rpop", pop["w"] / s + 60, pop["h"] / s + 40)
            want, page, end = None, None, time.time() + 3
            while time.time() < end:
                pop = _popup(p, "rpop")
                want = (pop["w"], pop["h"] - round(22 * s))
                page = tuple(round(float(v)) for v in p.js_eval("rpop", "innerWidth*devicePixelRatio+'x'+innerHeight*devicePixelRatio").split("x"))
                if _near(page, want, 3):
                    break
                time.sleep(0.05)
            print(f"  listresize {s}: popup resized to {pop['w']}x{pop['h']} px, page {page[0]}x{page[1]} px")
            if not _near(page, want, 3):
                fails.append(f"{case} {s}: resizable popup resized by its edge to {pop['w']}x{pop['h']} px: page "
                             f"{page[0]}x{page[1]} px, want {want[0]}x{want[1]} (below the title bar)")
            p.command(".winset \"rpop.is-visible=false\"")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.set_cvar("display.uiScale", 0)
        except ProbeError:
            pass
    return fails


def run_windpi(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe")
    odh("scene", case, 700, 500, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, table = [], []
    scales = [float(x) for x in os.environ.get("WINDPI_SCALES", "1.5,1").split(",")]
    try:
        p.wait_ready()
        for s in scales:
            scale_run(p, case, s, fails, table)
            skin_run(p, case, s, fails, table, s == scales[0])
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("mousepos", "off")
            p.set_cvar("display.uiScale", 0)
        except ProbeError:
            pass
    print("  scale | check | page asked | got | BYOND")
    for row in table:
        print("  " + " | ".join(str(x) for x in row))
    return fails
