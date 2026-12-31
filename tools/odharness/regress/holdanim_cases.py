"""Cases for holding map frames between the steps of looping icons, using scenes/holdanim."""
import os
import re
import time


def run_stepanim(case, golden, odh, Probe, ProbeError, server_log):
    """animate() with opendream.step_animations: the map is drawn about 60 times a second, never shows a value more than
    a step late, ends on the exact one, and leaves things that move alone. STEPANIM_OLD=1 leaves the cvar off."""
    p = Probe("odprobe", timeout=15)
    fails = []
    step = "false" if os.environ.get("STEPANIM_OLD") else "true"
    rate = 60

    def act(name):
        seen = len(re.findall(rf"HOLDANIM did {name}\b", server_log().read_text("utf-8", "replace")))
        p.command(f"act {name}")
        end = time.time() + 8
        while time.time() < end:
            if len(re.findall(rf"HOLDANIM did {name}\b", server_log().read_text("utf-8", "replace"))) > seen:
                return
            time.sleep(0.03)
        fails.append(f"{case}: {name}: not done")

    def drawn(secs):
        a = p.send("holdwalk")
        t = time.time()
        time.sleep(secs)
        b = p.send("holdwalk")
        secs = time.time() - t
        return (b["drawn"] - a["drawn"]) / secs, (b["held"] - a["held"]) / secs

    def race():
        """How far the still one was behind the one moved by pixel offsets, and the gliding one from it, in seconds"""
        act("race")
        late, off = [], []
        end = time.time() + 5
        while time.time() < end:
            red = {}
            for s in p.screen()["sprites"]:
                if s.get("name") in ("still", "shoved", "glider"):
                    red[s["name"]] = (s.get("color") or [1])[0]
            if len(red) < 3:
                continue
            if red["shoved"] == 0 and red["still"] == 0:
                break
            if 0.05 < red["shoved"] < 0.95:
                late.append((red["still"] - red["shoved"]) * 2)
                off.append(abs(red["glider"] - red["shoved"]) * 2)
        time.sleep(0.1)
        ends = {s["name"]: s.get("color") for s in p.screen()["sprites"] if s.get("name") in ("still", "shoved", "glider")}
        return late, off, ends

    try:
        odh("scene", "holdanim", 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
        p.wait_ready()
        p.set_cvar("display.vsync", "false")
        p.framewatch(10)
        act("steps")
        p.set_cvar("opendream.step_animations", "false")
        time.sleep(0.3)
        smooth, _ = drawn(1.5)
        for want in (rate, 30):
            p.set_cvar("opendream.step_animations_rate", want)
            p.set_cvar("opendream.step_animations", step)
            time.sleep(0.3)
            full, held = drawn(2)
            print(f"  {case}: {smooth:.0f} frames a second drawn when smooth; {want} steps: {full:.0f} drawn, {held:.0f} held")
            # The looping icons add 11 a second, and each pass of a loop ends with a frame of its own
            if not want * 0.8 < full < want * 1.2 + 16 or held < 100:
                fails.append(f"{case}: {want} steps a second: {full:.0f} frames a second drawn, {held:.0f} held")
        p.set_cvar("opendream.step_animations_rate", rate)
        p.set_cvar("opendream.hold_verify", "true")
        p.send("holdwalk", "reset")
        time.sleep(3)
        r = p.send("holdwalk")
        p.set_cvar("opendream.hold_verify", "false")
        print(f"  {case}: {r['verified']} held frames drawn again, {r['differ']} differ")
        if r["differ"] or r["verified"] < 50:
            fails.append(f"{case}: {r['differ']} of {r['verified']} held frames differ: {r['last']}")
        for on in (step, "false"):
            act("stepsoff")
            p.set_cvar("opendream.step_animations", on)
            late, off, ends = race()
            if len(late) < 15:
                fails.append(f"{case}: only {len(late)} looks at the colours")
                continue
            print(f"  {case}: stepped {on}: {len(late)} looks, still one behind by {min(late) * 1000:.1f} to {max(late) * 1000:.1f} ms, "
                  f"glider off by {max(off) * 1000:.2f} ms, ends {ends}")
            most = 1 / rate if on == "true" else 0
            if min(late) < -0.0005 or max(late) > most + 0.0005:
                fails.append(f"{case}: stepped {on}: behind by {min(late) * 1000:.1f} to {max(late) * 1000:.1f} ms, want 0 to {most * 1000:.1f}")
            if max(off) > 0.0005:
                fails.append(f"{case}: stepped {on}: the gliding one was off by {max(off) * 1000:.1f} ms, want 0")
            if any((c or [1])[:3] != [0, 0, 0] for c in ends.values()) or len(ends) < 3:
                fails.append(f"{case}: stepped {on}: ended on {ends}, want black")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        for name, value in (("opendream.hold_verify", "false"), ("opendream.step_animations", "false"),
                            ("opendream.step_animations_rate", rate), ("display.vsync", "true")):
            try:
                p.set_cvar(name, value)
            except Exception:  # noqa: BLE001 - the client may be gone
                pass
    return fails


def run_holdanim(case, golden, odh, Probe, ProbeError, server_log):
    """Looping icons, some out of step, one flicked, and an animated light: only the frames that show a new step are drawn,
    and each held one is what a full draw gives."""
    p = Probe("odprobe", timeout=15)
    fails = []

    def count(name):
        return len(re.findall(rf"HOLDANIM did {name}\b", server_log().read_text("utf-8", "replace")))

    def act(name):
        seen = count(name)
        p.command(f"act {name}")
        end = time.time() + 8
        while count(name) == seen and time.time() < end:
            time.sleep(0.03)
        if count(name) == seen:
            fails.append(f"{case}: {name}: not done")

    def drawn(secs):
        a = p.send("holdwalk")
        t = time.time()
        time.sleep(secs)
        b = p.send("holdwalk")
        secs = time.time() - t
        return (b["drawn"] - a["drawn"]) / secs, (b["held"] - a["held"]) / secs

    try:
        odh("scene", "holdanim", 640, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
        p.wait_ready()
        p.set_cvar("display.vsync", "false")
        p.set_cvar("opendream.engine_lighting", "true")
        p.set_cvar("opendream.light_anim", "true")
        p.framewatch(10)
        # Steps a second: mid 4, slow 3.03, uneven 1.9, three more mids out of step 4 each, fast 10, the light at most 13
        for name, most in (("", 13), ("offstep", 25), ("fast", 36), ("lit", 50)):
            if name:
                act(name)
                time.sleep(0.3)
            for look in ("0", "1") if name == "lit" else ("0",):
                p.set_cvar("opendream.light_look", look)
                time.sleep(0.2)
                full, held = drawn(1.5)
                print(f"  {case}: {name or 'start'}, look {look}: {full:.0f} frames a second drawn, {held:.0f} held")
                if full > most or full < 5 or held < full:
                    fails.append(f"{case}: {name or 'start'}, look {look}: {full:.0f} frames a second drawn (want 5 to {most}), {held:.0f} held")
        p.set_cvar("opendream.hold_verify", "true")
        p.send("holdwalk", "reset")
        # The frame right after a flick ends has to show the icon's own look again
        for i in range(10):
            act("flick")
            time.sleep(0.4 + i * 0.03)
        for look, walk in (("0", "false"), ("1", "true")):
            p.set_cvar("opendream.light_look", look)
            p.set_cvar("opendream.hold_walk", walk)
            for name in ("flick", "slide", "walk"):
                act(name)
                time.sleep(1)
        r = p.send("holdwalk")
        print(f"  {case}: {r['verified']} held frames drawn again, {r['differ']} differ")
        if r["differ"] or r["verified"] < 200:
            fails.append(f"{case}: {r['differ']} of {r['verified']} held frames differ: {r['last']}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        for name, value in (("opendream.hold_verify", "false"), ("opendream.hold_walk", "false"), ("opendream.light_look", "0"),
                            ("opendream.light_anim", "false"), ("opendream.engine_lighting", "false"), ("display.vsync", "true")):
            try:
                p.set_cvar(name, value)
            except Exception:  # noqa: BLE001 - the client may be gone
                pass
    return fails
