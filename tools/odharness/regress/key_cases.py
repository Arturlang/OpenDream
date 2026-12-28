"""Key names on a non-Latin layout (scenes/keylayout)."""
import json
import time

# (key from the page's keydown on a Russian layout, its keyCode, Shift, key the page must see)
KEYS = [("\u0446", 87, False, "w"), ("\u0426", 87, True, "W"), ("\u0444", 65, False, "a"), ("\u0436", 186, False, ";"),
        ("\u0445", 219, False, "["), ("\u03c9", 86, False, "v"), ("w", 87, False, "w"), ("\u00e9", 50, False, "\u00e9"),
        ("5", 53, False, "5"), ("Enter", 13, False, "Enter"), ("Shift", 16, True, "Shift")]


def run_keylayout(case, golden, odh, Probe, ProbeError, server_log):
    """Binding a key in a settings page with a Russian layout. The page must see "W" like the Any macro does, not the
    layout's letter. The events are made by a script with a Russian layout's letters, because the PC's own layout isn't
    changed. Real key events are only used to check the path through the client."""
    p = Probe("odprobe")
    odh("scene", case, 480, 360, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    fails = []

    def seen():
        text = log.read_bytes().decode("utf-8", "replace")
        return [ln.split("KEYS ", 1)[1].strip() for ln in text.splitlines() if "KEYS " in ln]

    def wait_seen(line, secs=5):
        end = time.time() + secs
        while time.time() < end and line not in seen():
            time.sleep(0.05)
        return line in seen()

    def wait(fn, secs=10):
        end = time.time() + secs
        while time.time() < end:
            if fn():
                return True
            time.sleep(0.1)
        return False

    def replies():
        return [str(r).split(" ", 1)[1] for r in p.send("jsreplies")["replies"]]  # "bindbrowser TEXT"

    def js(script):
        p.send("jsreplies")
        p.send("js", "bindbrowser", f"(new Image()).src='byond://odlog?n='+Date.now()+'&text=probe:'+encodeURIComponent({script});")
        got = []

        def look():
            got.extend(replies())
            return got
        wait(look, 5)
        return got[0] if got else None

    try:
        if not wait(lambda: js("String(!!document.getElementById('b'))") == "true", 40):
            return [f"{case}: the page did not load"]
        table = json.dumps([[k, code, shift] for k, code, shift, _ in KEYS])
        got = js("JSON.stringify(" + table + ".map(function(k) { return new KeyboardEvent('keydown', {key: k[0], keyCode: k[1], shiftKey: k[2]}).key; }))")
        got = json.loads(got) if got else []
        want = [w for *_, w in KEYS]
        print(f"  {case}: keydown {got}")
        if got != want:
            fails.append(f"{case}: a page sees {got}, want {want}")
        typed = js("new KeyboardEvent('keypress', {key: '\u0446', keyCode: 1094}).key")
        if typed != "\u0446":
            fails.append(f"{case}: typed text changed too: {typed!r}")

        # Real keys on the map and then in the page must give the same name
        p.send("keycombo", "W")
        if not wait_seen("macro W"):
            fails.append(f"{case}: no 'W' from the Any macro: {seen()}")
        p.send("mouseat", "bindbrowser", 200, 60, "left")
        js("(document.getElementById('b').focus(), 'ok')")
        p.send("keycombo", "W")
        if not wait_seen("page W 87"):
            fails.append(f"{case}: no 'W' in the page: {seen()}, focus {p.focus()}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
