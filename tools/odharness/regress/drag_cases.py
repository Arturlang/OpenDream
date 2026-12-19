"""UI-37: a press and release on the same object with a small move between them (scenes/dragclick)."""
import time


def run_dragclick(case, golden, odh, Probe, ProbeError, server_log):
    """A HUD button (96x32, screen cells 1-3 of the top row) and a map box (3,3). Press, move N px, release:
    inside the same object at the same place that is a Click() (BYOND starts a drag only when the pointer is over
    another object or place; TGMC sends a drop on the same object to ClickOn(), which does nothing for a HUD slot).
    Onto another object it is MouseDrop(). Before: a move of more than 3 px was a drag, the HUD button got
    MouseDrop(itself) and no Click()."""
    p = Probe("odprobe")
    odh("scene", case, 300, 300, "--od-only", "--wait", 0, "--cvar", p.cvar)
    # After the scene: the server log has two places, and before it the path is the previous scene's
    log = server_log()
    fails = []

    def got_since(start):
        text = log.read_bytes()[start:].decode("utf-8", "replace")
        return [ln.split("UI37 ", 1)[1].strip() for ln in text.splitlines() if "UI37 " in ln and "ready" not in ln]

    # (name, press point, release point, want): map pixels of the 160x160 view
    tries = [(f"wide +{n}", (48, 16), (48 + n, 16), "CLICK wide") for n in (1, 3, 8, 20, 40)]
    tries += [("wide to other", (48, 16), (144, 16), "DROP wide on the other")]
    tries += [(f"box +{n}", (80, 80), (80 + n, 80), "CLICK box") for n in (1, 3, 8)]
    tries += [("box to floor", (80, 80), (112, 80), "DROP box on the floor")]
    try:
        p.wait_ready()
        for name, (x0, y0), (x1, y1), want in tries:
            start = log.stat().st_size
            p.press(x0, y0)
            # The way there in steps, as a hand moves
            for k in (1, 2, 3):
                p.hover(x0 + (x1 - x0) * k / 3, y0 + (y1 - y0) * k / 3)
            p.release(x1, y1)
            got = []
            end = time.time() + 3
            while time.time() < end:
                got = got_since(start)
                if got:
                    break
                time.sleep(0.1)
            time.sleep(0.2)
            got = got_since(start)
            print(f"  {case}: {name}: {got}")
            if got != [want]:
                fails.append(f"{case}: {name}: got {got}, want [{want!r}]")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
