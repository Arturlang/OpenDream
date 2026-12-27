"""Second map controls and separate skin windows, like /tg/'s camera console and say box."""
import ctypes
import time
from ctypes import wintypes

from PIL import Image

# Colours of scenes/caminvis used in the maps below
COLOURS = {"K": (0, 0, 0), ".": (96, 96, 96), "R": (255, 0, 0), "G": (0, 255, 0), "B": (0, 0, 255),
           "Y": (255, 255, 0), "W": (255, 255, 255), "T": (128, 64, 0)}
# Tiles of the main map and of "cam" in BYOND 516, with see_invisible 25 and 101. BYOND only hides turfs above
# see_invisible on the main map.
CAMINVIS = {
    25: ("....... BB..... ....... ...W... YYY.... KKBGYG. RRR....", "....... BB..... ....... ...W... YYY.... TTBGYG. RRR...."),
    101: ("....... BBB.... ....... ...W... YYY.... TKBGYG. RRRRRR.", "....... BBB.... ....... ...W... YYY.... TTBGYG. RRRRRR."),
}


def tiles(im, left, size):
    """The colour letter of each tile in a 7x7 map, drawn at x = left with size x size pixels"""
    rows = []
    for y in range(7):
        row = ""
        for x in range(7):
            px = im.getpixel((int(left + (x + 0.5) * size / 7), int((y + 0.5) * size / 7)))
            row += min(COLOURS, key=lambda c: sum(abs(a - b) for a, b in zip(px, COLOURS[c])))
        rows.append(row)
    return " ".join(rows)


def run_caminvis(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe")
    odh("scene", case, 496, 280, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        for see, want in CAMINVIS.items():
            if see == 101:
                p.command("ghostsee")
            got, end = None, time.time() + 8
            while time.time() < end and got != want:
                p.framedump(1, 1)
                im = Image.open(sorted((p.dir / "framedump").glob("*.png"))[-1]).convert("RGB")
                got = (tiles(im, 0, 240), tiles(im, 240, 240))
                time.sleep(0.1)
            for name, g, w in zip(("main map", "cam"), got, want):
                if g != w:
                    fails.append(f"{case}: see_invisible {see}, {name} (rows from the top): {g}, want {w}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_saybar(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe")
    odh("scene", "sayfocus", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)

    def wait(test):
        end = time.time() + 4
        while time.time() < end:
            if test():
                return True
            time.sleep(0.05)
        return False

    def fullscreen(on):
        p.command(f".winset mainwindow.is-fullscreen={'true' if on else 'false'}")
        return wait(lambda: ("saywin" in p.send("oswindows")["in_client"]) == on)

    fails = []
    try:
        p.wait_ready()
        if "saywin" in p.send("oswindows")["title_bars"]:
            fails.append(f"{case}: the say box has a title bar at the start")
        # With all three lines at 150 % UI scale, the box is over 100 px high
        for size in ("231x30", "346x105"):
            if size == "346x105":
                p.command("saynobar")
                if not wait(lambda: p.winget("saywin", "titlebar") == "false"):
                    fails.append(f"{case}: browse() with titlebar=0 left the window's titlebar true")
            if not fullscreen(True):
                return fails + [f"{case}: the say box is not in the main window in fullscreen"]
            p.command("sayopen")
            p.command(f".winset saywin.size={size}")
            if not fullscreen(False):
                return fails + [f"{case}: the say box is still in the main window after fullscreen"]
            if not wait(lambda: p.winget("saywin", "is-visible") == "true"):
                fails.append(f"{case}: the say box is not shown")
            if "saywin" in p.send("oswindows")["title_bars"]:
                fails.append(f"{case}: after fullscreen the say box ({size}) has a title bar")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def os_titles(pid):
    """The titles of a process's windows as the OS has them, hidden windows too"""
    user32, titles = ctypes.windll.user32, []

    def add(window, _):
        owner = wintypes.DWORD()
        user32.GetWindowThreadProcessId(window, ctypes.byref(owner))
        if owner.value == pid:
            text = ctypes.create_unicode_buffer(200)
            user32.GetWindowTextW(window, text, 200)
            titles.append(text.value)
        return True

    user32.EnumWindows(ctypes.WINFUNCTYPE(ctypes.c_bool, wintypes.HWND, wintypes.LPARAM)(add), 0)
    return titles


def run_titlebar(case, golden, odh, Probe, ProbeError, scene_state):
    """winset titlebar, can-close and title of a skin window that is shown (boxwin in scenes/sayfocus)"""
    p = Probe("odprobe")
    odh("scene", "sayfocus", 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    pid = scene_state().get("scene_od_client")
    fails = []

    def wait(test):
        end = time.time() + 4
        while time.time() < end:
            if test():
                return True
            time.sleep(0.05)
        return False

    def shown():
        return [(w["size"], w["pos"]) for w in p.send("oswindows")["windows"] if w["id"] != 1 and w["visible"]]

    def has_bar():
        return "boxwin" in p.send("oswindows")["title_bars"]

    try:
        p.wait_ready()
        if not wait(has_bar):
            fails.append(f"{case}: the window has no title bar at the start")
        p.command(".winset \"boxwin.pos=350,320;boxwin.size=320x210;boxwin.is-visible=true\"")
        want = [("320x210", "350,320")]
        if not wait(lambda: shown() == want):
            fails.append(f"{case}: the shown windows are {shown()}, want {want}")
        for option, bar in (("titlebar=false", False), ("titlebar=true", True)):
            p.command(f".winset boxwin.{option}")
            if not wait(lambda: has_bar() == bar):
                fails.append(f"{case}: after winset {option} the window has {'no' if bar else 'a'} title bar")
            if not wait(lambda: shown() == want):
                fails.append(f"{case}: after winset {option} the shown windows are {shown()}, want {want}")
            if not wait(lambda: os_titles(pid).count("Box") == 1):
                fails.append(f"{case}: after winset {option} the titles are {os_titles(pid)}, want one \"Box\"")
        p.command(".winset boxwin.title=Crate")
        if not wait(lambda: "Crate" in os_titles(pid) and "Box" not in os_titles(pid)):
            fails.append(f"{case}: after winset title=Crate the titles are {os_titles(pid)}")
        p.command(".winset boxwin.is-visible=false")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
