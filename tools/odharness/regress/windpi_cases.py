"""Client case windpi (scenes/windpi, MISC-52): window geometry at display scales 1, 1.5 (and 1.25, 2 with
WINDPI_SCALES=1,1.25,1.5,2). BYOND 516 takes winset/winget pos and size and browse() size in display pixels; pages
see devicePixelRatio = the display scale and send CSS px times it (tgui drag.ts). The scale is simulated with the
client cvar display.uiScale (OD's UI scale; on a real monitor it comes from the display scale). No real input: the
page runs tgui's geometry code with synthetic mouse events, the native title drag gets its pointer from the probe.
"""
import os
import time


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
    sx, sy = got[0] + 50, got[1] + 10
    p.send("js", "tgwin", f"tgDrag({sx},{sy},120,60,4)")
    r = _wait_r(p, "tgwin")
    pop = _popup(p, "tgwin")
    dragged = (pop["x"], pop["y"])
    table.append((s, "tgui drag +120,+60", r.get("trail", ""), f"{dragged[0]},{dragged[1]}", f"{got[0] + 120},{got[1] + 60}"))
    if not _near(dragged, (got[0] + 120, got[1] + 60)):
        fails.append(f"{case} {s}: tgui drag by 120,60 from {got[:2]}: window at {dragged} (trail {r.get('trail')})")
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


def run_windpi(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe")
    odh("scene", case, 700, 500, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, table = [], []
    scales = [float(x) for x in os.environ.get("WINDPI_SCALES", "1,1.5").split(",")]
    try:
        p.wait_ready()
        for s in scales:
            scale_run(p, case, s, fails, table)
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
