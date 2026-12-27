"""Second map controls and separate skin windows, like /tg/'s camera console and say box."""
import ctypes
import json
import time
from ctypes import wintypes
from pathlib import Path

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


def os_frames(pid):
    """{title: (caption, sysmenu and minimize if it has them, client size)} of a process's windows, including hidden ones"""
    user32, frames = ctypes.windll.user32, {}

    def add(window, _):
        owner = wintypes.DWORD()
        user32.GetWindowThreadProcessId(window, ctypes.byref(owner))
        if owner.value == pid:
            text, area, outer = ctypes.create_unicode_buffer(200), wintypes.RECT(), wintypes.RECT()
            user32.GetWindowTextW(window, text, 200)
            user32.GetClientRect(window, ctypes.byref(area))
            user32.GetWindowRect(window, ctypes.byref(outer))
            style = user32.GetWindowLongW(window, -16)
            # SDL keeps the caption style on windows without a title bar
            has = ["caption"] if outer.bottom - outer.top - area.bottom > 20 else []
            has += [name for name, bit in (("sysmenu", 0x80000), ("minimize", 0x20000)) if style & bit]
            frames[text.value] = has, (area.right, area.bottom)
        return True

    user32.EnumWindows(ctypes.WINFUNCTYPE(ctypes.c_bool, wintypes.HWND, wintypes.LPARAM)(add), 0)
    return frames


def run_titlebar(case, golden, odh, Probe, ProbeError, scene_state):
    """titlebar, can-close and can-minimize set by winset and browse() on the main window, a skin window and popups
    (scenes/barwinset), compared with BYOND's windows"""
    want = json.loads((Path(__file__).resolve().parent / "golden" / f"client_{case}.json").read_text("utf-8"))
    scene = Path(__file__).resolve().parent.parent / "scenes" / "barwinset"
    for old in (*scene.glob("step_*.txt"), scene / "events_od.txt"):
        old.unlink(missing_ok=True)
    p = Probe("odprobe")
    odh("scene", "barwinset", 400, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    pid = scene_state().get("scene_od_client")
    fails, sizes = [], {}

    def frames():
        got = {}
        for title, (has, size) in os_frames(pid).items():
            name = "mainwindow" if title.startswith("Bars") else {"Box": "boxwin", "Crate": "boxwin"}.get(title)
            if name:
                got[name] = has
                if sizes.setdefault(name, size) != size:
                    got[name + " size"] = size
        for pop in p.popups():
            # Popups are drawn in the game window and have no system menu or minimize button
            has = ["caption"] if pop["title"] is not None else []
            got[pop["name"]] = has + (["close"] if pop["close_w"] else [])
        return got

    def as_od(row):
        """BYOND's frame as OD reports it. Buttons only show in a title bar, so windows without one have none."""
        out = {}
        for name, has in row.items():
            if "caption" not in has:
                out[name] = []
            elif name.endswith("pop"):
                out[name] = ["caption"] + (["close"] if "sysmenu" in has else [])
            else:
                out[name] = has
        return out

    def settle(step, row):
        row, end = as_od(row), time.time() + 6
        while time.time() < end:
            got = {n: (h if n.endswith("size") or "caption" in h else []) for n, h in frames().items()}
            if got == row:
                return
            time.sleep(0.05)
        fails.append(f"{case}: {step}: " + ", ".join(f"{n} {got.get(n)}, BYOND {row.get(n)}" for n in {**row, **got} if got.get(n) != row.get(n)))

    try:
        p.wait_ready()
        for i, (step, row) in enumerate(want.items()):
            if i:
                (scene / f"step_{i}.txt").write_text("x")
            settle(step, row)
        p.command(".winset boxwin.title=Crate")
        end = time.time() + 4
        while time.time() < end and "Crate" not in os_frames(pid):
            time.sleep(0.05)
        if "Crate" not in os_frames(pid):
            fails.append(f"{case}: after winset title=Crate the titles are {list(os_frames(pid))}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        for old in scene.glob("step_*.txt"):
            old.unlink(missing_ok=True)
    return fails
