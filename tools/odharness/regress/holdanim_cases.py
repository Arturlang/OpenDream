"""Cases for holding map frames between the steps of looping icons, using scenes/holdanim."""
import re
import time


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
