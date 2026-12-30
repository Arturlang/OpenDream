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


def run_heldaim(case, golden, odh, Probe, ProbeError, scenes):
    """Holds a button on the map with a still mouse while the player walks (scenes/heldaim). Every new atom under the mouse
    must send a MouseDrag(), since TGMC guns aim with it, and releasing must still be a Click(). Runs through the input
    manager with each button and modifier key. With a click catcher over the whole view, each new tile counts too.
    Holding the middle button must not leave an aimbot mark, pressing or releasing Shift must not end the hold, and
    recoil (an animated client.pixel_x) must not move the aim."""
    p = Probe("odprobe")
    events, cmd_file = scenes / case / "events_od.txt", scenes / case / "go.txt"
    odh("scene", case, 288, 288, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails, sent = [], [0]

    def text():
        return events.read_text("utf-8", "replace") if events.exists() else ""

    def wait_for(part, start=0, secs=8):
        end = time.time() + secs
        while time.time() < end:
            if part in text()[start:]:
                return True
            time.sleep(0.03)
        return False

    def cmd(what):
        sent[0] += 1
        cmd_file.write_text(f"{sent[0]} {what}", "utf-8")
        if not wait_for(f"done {sent[0]}\n"):
            raise ProbeError(f"the scene did not do '{what}'")

    def held(at, *acts, mod=None, button="MouseLeft", catcher=False):
        """Presses at a view pixel, performs the acts (a scene command, "+KEY", "-KEY" or a point to move to), releases
        and returns the log lines"""
        cmd("start")
        if catcher:
            cmd("catcher")
        start = len(text())
        p.send("mousemove", *at)
        if mod:
            p.send("keydown", mod)
        p.send("keydown", button)
        wait_for("MouseDown", start)
        for act in acts:
            if act[0] in ("+", "-"):
                p.send("keydown" if act[0] == "+" else "keyup", act[1:])
                time.sleep(0.15)
            elif isinstance(act, str):
                cmd(act)
            else:
                p.send("mousemove", *act)
                time.sleep(0.15)
        p.send("keyup", button)
        if mod and f"-{mod}" not in acts:
            p.send("keyup", mod)
        wait_for("MouseUp", start)
        time.sleep(0.2)
        return [ln.split(" ", 1)[1] for ln in text()[start:].splitlines()]

    def overs(lines):
        return [ln.split("over=")[1].split(" ")[0] for ln in lines if ln.startswith("MouseDrag")]

    tile, box = (208, 144), (208, 112)  # view pixels. The tile is 2 east of the mob, the box one north of that
    walk = ["13,6", "14,6", "15,6", "16,6", "17,6"]
    tries = [("walk", (tile, "east"), {}, walk), ("walk with ctrl", (tile, "east"), {"mod": "Control"}, walk),
             ("walk with shift", (tile, "east"), {"mod": "Shift"}, walk),
             ("walk with alt", (tile, "east"), {"mod": "Alt"}, walk),
             ("right button", (tile, "east"), {"button": "MouseRight"}, walk),
             ("middle button", (tile, "east"), {"button": "MouseMiddle"}, walk),
             ("shift pressed in the hold", (tile, "+Shift", "east", "-Shift"), {}, walk),
             ("shift let go in the hold", (tile, "-Shift", "east"), {"mod": "Shift"}, walk),
             ("recoil", (tile, "recoil"), {}, []),
             ("recoil on the click catcher", (tile, "recoil"), {"catcher": True}, []),
             ("view moved", (tile, "pan"), {}, ["14,6"]),
             ("click catcher", (tile, "east"), {"catcher": True}, ["catcher"] * 5),
             ("walk off the box", (box, "east"), {}, [t.replace(",6", ",7") for t in walk]),
             ("on the hud", ((240, 48), "east"), {}, []),
             ("nothing moves", (tile, "wait"), {}, [])]
    try:
        p.wait_ready()
        if not wait_for("ready", 0, 10):
            return [f"{case}: scene not ready"]
        for name, args, how, want in tries:
            lines = held(*args, **how)
            got = overs(lines)
            print(f"  {case}: {name}: over {got}")
            if got != want:
                fails.append(f"{case}: {name}: MouseDrag over {got}, want {want}")
            if not lines[-1].startswith("Click "):
                fails.append(f"{case}: {name}: the release gave {lines[-1]}, want a Click")
            elif "mark=null" not in lines[-1]:
                fails.append(f"{case}: {name}: an aimbot mark is left: {lines[-1]}")
            calls = [sum(ln.startswith(k) for ln in lines) for k in ("MouseDown", "MouseUp", "Click")]
            if calls != [1, 1, 1]:
                fails.append(f"{case}: {name}: MouseDown, MouseUp, Click came {calls} times, want 1 each")
            drags = [ln for ln in lines if ln.startswith("MouseDrag")]
            bad = [ln for ln in drags if "screen-loc=7:17," not in ln or ("ctrl=1" in ln) != (how.get("mod") == "Control")]
            if bad:
                fails.append(f"{case}: {name}: wrong params: {bad[0]}")
        # Another object moves under the mouse and away again
        got = overs(held(box, "east", "box"))
        print(f"  {case}: the box under the mouse: over {got[-3:]}")
        if got[-3:] != ["17,7", "box", "17,7"]:
            fails.append(f"{case}: the box came under the mouse: over {got}, want ..., 17,7, box, 17,7")
        # A real drag still ends in a drop
        lines = held(tile, (240, 144), "east")
        if overs(lines)[-1:] != ["18,6"] or not lines[-1].startswith("MouseDrop"):
            fails.append(f"{case}: a drag, then a walk: over {overs(lines)}, last {lines[-1]}, want 18,6 and MouseDrop")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("mousepos", "off")
        except ProbeError:
            pass
    return fails
