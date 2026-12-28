"""pastepage: Ctrl+V and Shift+Insert in a page through the engine's clipboard (scenes/pastepage, web.engine_clipboard),
like a Linux client on Wayland. Uses the probe's fake clipboard. Native pastes are blocked in the page, so the real
clipboard is never read. Copy and cut are only tested in WSL because Chromium also writes to the real clipboard.
PASTEPAGE_BREAK=1 turns the option off, which has to fail the case."""
import os, time


def run_pastepage(case, golden, odh, Probe, ProbeError, scene_cvars):
    p = Probe("odprobe", timeout=20)
    broken = os.environ.get("PASTEPAGE_BREAK") == "1"
    scene_cvars.extend(["--cvar", f"web.engine_clipboard={'false' if broken else 'true'}"])
    try:
        odh("scene", "pastepage", 640, 480, "--od-only", "--wait", 0)
    finally:
        del scene_cvars[-2:]
    fails = []

    def js(expr):
        return p.js_eval("pagebrowser", expr)

    def check(what, expr, want):
        end = time.time() + 3
        got = js(expr)
        while got != want and time.time() < end:
            time.sleep(0.05)
            got = js(expr)
        print(f"  {case}: {what}: {got!r}")
        if got != want:
            fails.append(f"{case}: {what} gave {got!r}, want {want!r}")

    try:
        p.wait_ready()
        if p.send("clipboard", "none").get("text") != "none":
            return [f"{case}: the client has no fake clipboard"]
        p.command("focuspage")
        end = time.time() + 10
        while time.time() < end and "pagebrowser" not in str(p.focus().get("focus")):
            time.sleep(0.05)
        js("[document, el('f').contentDocument].map(function(d) { d.addEventListener('paste', function(e) {"
           "if (e.isTrusted) { e.preventDefault(); e.stopImmediatePropagation(); evs.push('native'); } }, true); }).length")

        for n, box in enumerate(("t", "i", "r", "w", "x")):
            text = f"\u0161alom 'q' \"{n}\""
            p.send("clipboard", text)
            js(f"put('{box}','old')")
            p.send("keycombo", "V", "ctrl")
            check(f"paste into {box}", f"el('{box}').value", text)
            if box == "r":
                check("events of a paste", "evs.join()", "paste,input")
        p.send("clipboard", "again")
        js("put('t','old')")
        p.send("keycombo", "Insert", "shift")
        check("Shift+Insert", "el('t').value", "again")
        p.send("clipboard", "a text longer than twenty letters")
        js("put('i','')")
        p.send("keycombo", "V", "ctrl")
        check("paste into a short box", "el('i').value", "a text longer than t")
        js("put('h','')")
        p.send("keycombo", "V", "ctrl")
        check("a page that takes the paste", "el('h').value", "took a text longer than twenty letters")
        js("put('n','old')")
        p.send("keycombo", "V", "ctrl")
        time.sleep(0.3)
        check("a page that stops the key", "el('n').value", "old")
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]
    return fails
