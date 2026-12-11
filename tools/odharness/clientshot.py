"""Shots and films of an OD client window from the client itself (HARNESS-12). An OS capture (PrintWindow, a screen
grab) is black while the screen is locked; the probe's winshot / winfilm read the window's drawn image back from the
GPU (maps, UI, browser pages, popups). This puts that image in the window's OS frame, so a file has the size and
client-area place an OS capture had: window rect, title bar rows dark grey (32,32,32), other frame pixels black.

Window geometry comes from user32 (works while locked). The client needs opendream.test_probe_dir."""
import ctypes
import os
import shutil
import time
from ctypes import wintypes
from pathlib import Path

user32 = ctypes.WinDLL("user32", use_last_error=True)
user32.SetProcessDPIAware()  # physical pixels, as win32.ps1
EnumWindowsProc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
user32.EnumWindows.argtypes = [EnumWindowsProc, wintypes.LPARAM]
user32.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
user32.IsWindowVisible.argtypes = [wintypes.HWND]
user32.GetWindowRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
user32.GetClientRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
user32.ClientToScreen.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.POINT)]
user32.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
user32.GetWindowTextLengthW.argtypes = [wintypes.HWND]

TITLE_BAR = (32, 32, 32)


def text(hwnd):
    n = user32.GetWindowTextLengthW(hwnd)
    buf = ctypes.create_unicode_buffer(n + 1)
    user32.GetWindowTextW(hwnd, buf, n + 1)
    return buf.value


def window(pid, title=None):
    """The window win32.ps1 Get-MainWindow picks: hwnd:N, else the largest visible one of the process (title: a
    substring of its text; "<empty>": no text). Gives (hwnd, is the process's main window)."""
    if title and title.startswith("hwnd:"):
        hwnd = int(title[5:])
        return hwnd, hwnd == window(pid)[0]
    best, best_area = None, -1

    def cb(hwnd, _):
        nonlocal best, best_area
        owner = wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
        if owner.value != int(pid) or not user32.IsWindowVisible(hwnd):
            return True
        t = text(hwnd)
        if (title == "<empty>" and t) or (title and title != "<empty>" and title not in t):
            return True
        r = wintypes.RECT()
        user32.GetWindowRect(hwnd, ctypes.byref(r))
        area = (r.right - r.left) * (r.bottom - r.top)
        if area > best_area:
            best, best_area = hwnd, area
        return True

    user32.EnumWindows(EnumWindowsProc(cb), 0)
    if best is None:
        raise SystemExit(f"process {pid} has no visible window" + (f" titled {title!r}" if title else ""))
    return best, not title or best == window(pid)[0]


def geometry(hwnd):
    """(window w, h, client x, y in the window, client w, h)"""
    r, c, o = wintypes.RECT(), wintypes.RECT(), wintypes.POINT()
    user32.GetWindowRect(hwnd, ctypes.byref(r))
    user32.GetClientRect(hwnd, ctypes.byref(c))
    user32.ClientToScreen(hwnd, ctypes.byref(o))
    return r.right - r.left, r.bottom - r.top, o.x - r.left, o.y - r.top, c.right, c.bottom


def framed(client, geo):
    """The client image in an image of the whole window, as an OS capture lays it out"""
    from PIL import Image
    w, h, x, y, cw, ch = geo
    im = Image.new("RGB", (max(w, 1), max(h, 1)), (0, 0, 0))
    if y > 0:
        im.paste(TITLE_BAR, (0, 0, w, y))
    im.paste(client.convert("RGB").crop((0, 0, cw, ch)), (x, y))
    return im


def probe_title(hwnd, main):
    """The probe's window selector: "" for the main window, else "=" and the OS window's title"""
    return "" if main else "=" + text(hwnd)


def shot(probe, pid, out, title=None):
    """One shot of the window into out (png). Gives the line win32.ps1 shot prints."""
    from PIL import Image
    hwnd, main = window(pid, title)
    t0 = time.time()
    res = probe.send("winshot", probe_title(hwnd, main))
    geo = geometry(hwnd)
    with Image.open(probe.dir / res["file"]) as client:
        client.load()
        im = framed(client, geo)
    note = "" if (res["w"], res["h"]) == geo[4:] else f" (client frame {res['w']}x{res['h']}, OS client {geo[4]}x{geo[5]})"
    im.save(out)
    w, h, x, y, cw, ch = geo
    return f"{w}x{h} -> {out} client={x},{y},{cw}x{ch} from the client's own frame in {(time.time() - t0) * 1000:.0f} ms{note}"


def film(probe, pid, ms, out_dir, title=None):
    """Each drawn frame for ms into out_dir/<ms since start>.png (a frame the same as the one before is a copy).
    Gives the line win32.ps1 film prints."""
    from PIL import Image
    hwnd, main = window(pid, title)
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    old = probe.timeout
    probe.timeout = ms / 1000 + 15
    try:
        res = probe.send("winfilm", ms, probe_title(hwnd, main))
    finally:
        probe.timeout = old
    geo = geometry(hwnd)
    src = probe.dir / "winfilm"
    last = None
    n = 0
    lines = [ln.split() for ln in (src / "index.txt").read_text("utf-8").splitlines() if ln.strip()]
    for stamp, name in lines:
        f = out_dir / f"{stamp}.png"
        if f == last:  # two frames in one ms: the first is kept
            continue
        if name == "same":
            if last is None:
                continue
            try:
                os.link(last, f)  # a hard link: no copy of the bytes
            except OSError:
                shutil.copyfile(last, f)
        else:
            with Image.open(src / name) as client:
                client.load()
                framed(client, geo).save(f, compress_level=1)
        last = f
        n += 1
    return f"{n} shots in {res['ms']:.0f} ms -> {out_dir} (client's own frames, {res['kept']} different)"
