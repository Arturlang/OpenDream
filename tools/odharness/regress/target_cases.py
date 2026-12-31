"""Cases for the render targets of plane masters and atoms, using scenes/rendertargets."""
import os
import re
import time


def ready(p, server_log):
    """Waits for the client, and returns a function that runs an act of the scene"""
    def count(name):
        return len(re.findall(rf"RENDERTARGETS did {name}\b", server_log().read_text("utf-8", "replace")))

    def act(name, limit=8):
        seen = count(name)
        p.command(f"act {name}")
        end = time.time() + limit
        while count(name) == seen:
            if time.time() > end:
                raise TimeoutError(f"act {name} not done")
            time.sleep(0.03)

    p.wait_ready()
    p.set_cvar("display.vsync", "false")
    p.framewatch(10)
    return act


def reset(p, **cvars):
    for name, value in cvars.items():
        try:
            p.set_cvar("opendream." + name, value)
        except Exception:  # noqa: BLE001 - the client may be gone
            pass


def run_planefilters(case, golden, odh, Probe, ProbeError, server_log):
    """opendream.direct_plane_filters: plane masters with only filters need fewer passes, and look exactly the same.
    PLANEFILTERS_OLD=1 leaves the cvar off."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "rendertargets", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    act = ready(p, server_log)
    fails = []
    try:
        act("filters")
        time.sleep(0.5)

        def passes():
            p.framewatch(5)
            a = p.send("atomtargets")
            p.framewatch(20)
            b = p.send("atomtargets")
            n = b["frames"] - a["frames"]
            return (b["copies"] - a["copies"]) / n, (b["filtered"] - a["filtered"]) / n

        p.set_cvar("opendream.plane_hold", "false")  # Kept planes make no passes
        p.set_cvar("opendream.direct_plane_filters", "false")
        old, _ = passes()
        p.set_cvar("opendream.direct_plane_filters", "false" if os.environ.get("PLANEFILTERS_OLD") else "true")
        new, direct = passes()
        p.set_cvar("opendream.plane_hold", "true")
        p.send("planehold", "verify", "on")
        p.framewatch(60)
        r = p.send("planehold", "get")
        p.send("planehold", "verify", "off")
        print(f"  {case}: copies a frame {old:.1f} -> {new:.1f}, {direct:.1f} planes filtered straight into their target; "
              f"{r['compared']} frames compared, {r['differ']} differ")
        # 15 filtered planes. Those left: no filter that does anything, MASK_SWAP and wave
        if direct != 12 or old - new != 12:
            fails.append(f"{case}: {direct} planes filtered straight into their target, copies {old} -> {new}, want 12 fewer")
        if r["differ"] or r["compared"] < 30:
            fails.append(f"{case}: {r['differ']} of {r['compared']} frames differ: {r['last']}")
    except (ProbeError, TimeoutError) as e:
        fails.append(f"{case}: {e}")
    finally:
        reset(p, direct_plane_filters="true", plane_hold="true")
    return fails


def run_atomtargets(case, golden, odh, Probe, ProbeError, server_log):
    """opendream.keep_atom_targets: render targets of atoms that look the same aren't drawn again, and the kept ones are
    what a new draw gives. ATOMTARGETS_OLD=1 leaves the cvar off, ATOMTARGETS_BREAK=1 never draws them again."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "rendertargets", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    act = ready(p, server_log)
    fails = []
    try:
        p.send("atomtargets", "break", "on" if os.environ.get("ATOMTARGETS_BREAK") else "off")
        p.set_cvar("opendream.keep_atom_targets", "false" if os.environ.get("ATOMTARGETS_OLD") else "true")
        act("targets")
        p.framewatch(10)
        a = p.send("atomtargets")
        p.framewatch(60)
        b = p.send("atomtargets")
        n = b["frames"] - a["frames"]
        kept, drawn = (b["kept"] - a["kept"]) / n, (b["drawn"] - a["drawn"]) / n
        print(f"  {case}: {kept:.1f} targets kept and {drawn:.2f} drawn a frame")
        # 12 still ones, the outlined one, two that change later, two that loop. One fades in every frame
        if kept < 14 or drawn > 2.5:
            fails.append(f"{case}: {kept:.1f} render targets kept a frame and {drawn:.2f} drawn, want 14 or more and 2.5 at most")
        p.set_cvar("opendream.keep_atom_targets_verify", "true")
        p.send("atomtargets", "reset")
        act("change", 20)
        p.framewatch(10)
        r = p.send("atomtargets")
        print(f"  {case}: {r['verified']} kept targets drawn again, {r['differ']} differ")
        if r["differ"] or r["verified"] < 500:
            fails.append(f"{case}: {r['differ']} of {r['verified']} kept targets differ: {r['last']}")
    except (ProbeError, TimeoutError) as e:
        fails.append(f"{case}: {e}")
    finally:
        try:
            p.send("atomtargets", "break", "off")
        except Exception:  # noqa: BLE001 - the client may be gone
            pass
        reset(p, keep_atom_targets="true", keep_atom_targets_verify="false")
    return fails


def run_mastertint(case, golden, odh, Probe, ProbeError, server_log, grab_frames):
    """A plane master with a render_target and a colour matrix (half as bright, and a bit of the red goes to
    green) that a relay shows: the matrix counts once."""
    p = Probe("odprobe", timeout=20)
    odh("scene", "rendertargets", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    act = ready(p, server_log)
    fails = []
    try:
        act("tint")
        time.sleep(0.3)
        frame = grab_frames(p, 1, 0)[0].convert("RGB")
        w, h = frame.size
        # The middle tile is white with a black bar that moves
        box = [frame.getpixel((x, y)) for x in range(w // 2 - 12, w // 2 + 12) for y in range(h // 2 - 12, h // 2 + 12)]
        most = max(box)
        print(f"  {case}: brightest {most}")
        if any(abs(c - want) > 2 for c, want in zip(most, (127, 153, 127))):
            fails.append(f"{case}: the white icon came out as {most}, want (127, 153, 127)")
    except (ProbeError, TimeoutError) as e:
        fails.append(f"{case}: {e}")
    return fails
