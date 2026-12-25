"""Cases for the map's kept sprite list, using scenes/keptlist. KEPTLIST_BREAK=1 or KEPTLIST_OLD=1 should make them fail."""
import os
import re
import time
from pathlib import Path

import numpy as np
from PIL import Image

from fov_cases import settled

OUT = Path(__file__).resolve().parent.parent / "out" / "keptlist"

# (act, how long it takes in seconds, whether to compare the picture with the list off)
ACTS = [
    ("look", 0, False), ("colour", 0, False), ("layer", 0, False), ("overlayadd", 0, False), ("overlaycut", 0, False),
    ("turflook", 0, False), ("turfoverlay", 0, False), ("turfnew", 0, False), ("wallbreak", 0, False),
    ("walkeast", 0.5, False), ("walknorth", 0.5, True), ("jump", 0, False),
    ("belowlook", 0, False), ("belowturf", 0, False), ("belowwalk", 0.3, True),
    ("turfimage", 0, False), ("objimage", 0, True), ("turfimageoff", 0, False), ("objimageoff", 0, False),
    ("master", 0, False), ("mastergone", 0, False), ("masterback", 0, False), ("plane", 0, True),
    ("turfanim", 0.4, False), ("objanim", 0.4, False), ("turfflick", 0.4, False), ("objflick", 0.4, True),
    ("hide", 0, False), ("seehidden", 0, False), ("seenormal", 0, False),
    ("wall", 0, False), ("seeturfs", 0, False), ("seeall", 0, True), ("seeless", 0, False),
    ("area", 0, False), ("areagrow", 0, True), ("del", 0, False), ("new", 0, False),
    ("group", 0, False), ("target", 0, False), ("maptext", 0, False), ("many", 0, True),
    ("buttonlook", 0, False), ("buttonmove", 0, False), ("buttonanim", 0.4, True), ("buttonhide", 0, False),
    ("buttonshow", 0, True), ("buttonimage", 0, True), ("buttonimageoff", 0, False), ("buttonwide", 0, True),
    ("eyeoff", 0, None), ("buttonoff", 0, None), ("eyeback", 0, True),
    ("ungroup", 0, False), ("particles", 0, False), ("particlesoff", 0, True),
    ("visadd", 0, False), ("vislook", 0, False), ("visanim", 0.4, False), ("visimage", 0, False), ("visimageoff", 0, True),
    ("viscut", 0, False), ("belowanim", 0.4, False), ("belowobjanim", 0.4, True), ("belownew", 0, False),
    ("belowdel", 0, False), ("crossout", 0.4, False), ("crossin", 0.4, True), ("faraway", 0, False), ("animstop", 0.2, True),
    ("eyeeast", 0.4, True), ("eyewest", 0.4, False),
    ("boxless", 0, False), ("edgeholes", 0.2, False), ("eyeeast", 0.6, False), ("eyewest", 0.6, True), ("rays", 0, True), ("hiddenturf", 0, False), ("hiddenarea", 0, True), ("dimopen", 0, False), ("dimeast", 0.4, True),
    ("raysoff", 0, False), ("down", 0, False), ("up", 0, True),
]


def _use(p, on, verify=False):
    p.set_cvar("opendream.kept_list", "true" if on else "false")
    p.set_cvar("opendream.kept_list_verify", "true" if verify else "false")


def _picture(p, case, name, fails):
    """Checks that the picture and the atoms under the mouse are identical with the list on and off"""
    shots, names = {}, {}
    for on in (True, False):
        _use(p, on)
        shots[on] = settled(p)
        if shots[on] is None:
            fails.append(f"{case}: {name}: no frame")
            return
        h, w = shots[on].shape[:2]
        names[on] = p.pickgrid(8, 8, w - 8, h - 8, 24)
    if shots[True].shape != shots[False].shape:
        fails.append(f"{case}: {name}: frame sizes differ")
        return
    diff = int((np.abs(shots[True] - shots[False]).max(axis=2) > 0).sum())
    if diff:
        for on, img in shots.items():
            Image.fromarray(img.astype(np.uint8)).save(OUT / f"{case}_{name}_{'on' if on else 'off'}.png")
        fails.append(f"{case}: {name}: {diff} px differ with the list on and off")
    if names[True] != names[False]:
        at = [i for i, (a, b) in enumerate(zip(names[True], names[False])) if a != b]
        _use(p, True)
        settled(p)
        again = p.pickgrid(8, 8, w - 8, h - 8, 24)
        fails.append(f"{case}: {name}: {len(at)} points give another atom (point: on, off, on again): " +
                     ", ".join(f"{i}: {names[True][i]}, {names[False][i]}, {again[i]}" for i in at[:4]))


def run_drawcuts(case, golden, odh, Probe, ProbeError, server_log):
    """Checks that kept sprites use the fast path and empty planes share one cleared target, and that neither changes
    the picture or what the mouse picks. DRAWCUTS_OLD=1 turns both off and should fail."""
    OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=15)
    odh("scene", "keptlist", 480, 480, "--od-only", "--wait", 0, "-D", "EMPTYMASTER", "--cvar", p.cvar)
    fails = []
    use = "off" if os.environ.get("DRAWCUTS_OLD") == "1" else "on"

    def switch(state):
        p.send("drawcuts", "still", state, "clear", state)

    def same(name):
        shots, names = {}, {}
        for state in ("on", "off"):
            switch(state)
            # Toggling the list forces a redraw, a held frame would hide a difference
            p.set_cvar("opendream.kept_list", "false")
            p.framewatch(2)
            p.set_cvar("opendream.kept_list", "true")
            p.framewatch(4)
            shots[state] = settled(p)
            if shots[state] is None:
                fails.append(f"{case}: {name}: no frame")
                return
            h, w = shots[state].shape[:2]
            names[state] = p.pickgrid(8, 8, w - 8, h - 8, 24)
        diff = int((np.abs(shots["on"] - shots["off"]).max(axis=2) > 0).sum())
        if diff:
            fails.append(f"{case}: {name}: {diff} px differ on / off")
        if names["on"] != names["off"]:
            fails.append(f"{case}: {name}: other atoms under the mouse on / off")
        switch("on")

    try:
        p.wait_ready()
        _use(p, True)
        switch(use)
        settled(p)
        p.framewatch(5)
        a = p.send("drawcuts")
        p.framewatch(60)
        b = p.send("drawcuts")
        n = max(1, b["frames_rendered"] - a["frames_rendered"])
        still = (b["still_drawn"] - a["still_drawn"]) / n
        clears = (b["empty_clears"] - a["empty_clears"]) / n
        print(f"  {case}: a drawn frame: {still:.0f} sprites drawn the short way, {clears:.2f} clears of empty planes ({n} drawn)")
        if still < 300:
            fails.append(f"{case}: {still:.0f} sprites a frame drawn the short way (want 300)")
        if clears > 0.2:
            fails.append(f"{case}: {clears:.2f} clears of empty planes a frame (want under 0.2)")
        same("made")
        for name in ("look", "colour", "layer", "overlayadd", "turflook", "walknorth", "turfimage", "objimage", "plane",
                     "fill", "unfill", "turfanim", "turfflick", "area", "group", "target", "maptext", "many", "eyeeast", "hiddenarea"):
            p.command(f"act {name}")
            _wait_done(server_log, name)
            time.sleep(0.4)
            same(name)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            switch("on")
        except Exception:  # noqa: BLE001 - the client can be gone
            pass
    return fails


def _done(server_log, name):
    return re.search(rf"KEPTLIST did {name}\b", server_log().read_text("utf-8", "replace")) is not None


def _wait_done(server_log, name, timeout=5):
    end = time.time() + timeout
    while time.time() < end and not _done(server_log, name):
        time.sleep(0.03)


def run_keptlist(case, golden, odh, Probe, ProbeError, server_log, side=False):
    OUT.mkdir(parents=True, exist_ok=True)
    p = Probe("odprobe", timeout=15)
    odh("scene", "keptlist", 480, 480, "--od-only", "--wait", 0, *(["-D", "SIDE"] if side else []), "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        settled(p)
        _picture(p, case, "made", fails)
        p.send("keptlist", "break", "on" if os.environ.get("KEPTLIST_BREAK") == "1" else "off")
        p.send("keptlist", "reset")
        _use(p, True, True)
        p.framewatch(15)
        last = p.send("keptlist")
        for name, wait, picture in ACTS:
            p.command(f"act {name}")
            _wait_done(server_log, name)
            time.sleep(wait)
            if picture is None:  # The eye is off the map, so nothing is drawn until it's back
                time.sleep(0.3)
                continue
            p.framewatch(12)
            now = p.send("keptlist")
            frames = now["verified"] - last["verified"]
            if name == "hiddenarea" and not now["hidden_turfs"]:
                fails.append(f"{case}: {name}: no hidden turf drawn")
            if now["differ"] > last["differ"]:
                fails.append(f"{case}: {name}: {now['differ'] - last['differ']} of {frames} frames differ: {now['last']}")
            if frames < 5:
                fails.append(f"{case}: {name}: only {frames} frames checked")
            if picture:
                _picture(p, case, name, fails)
                _use(p, True, True)
                p.framewatch(6)
                now = p.send("keptlist")
            last = now
        print(f"  {case}: screen objects kept in {last['screen_kept']} frames, {last['screen_checked']} checked, "
              f"{last['screen_differ']} differ")
        if not last["screen_checked"]:
            fails.append(f"{case}: the screen objects were never kept")
        share = last["list_sprites"] / max(1, last["list_sprites"] + last["loose_sprites"])
        print(f"  {case}: {len(ACTS)} changes, {last['verified']} frames checked ({last['verified_sprites']} sprites), "
              f"{last['differ']} differ, {share:.0%} of the sprites from the list, fallback {last['fallback']}")
        missing = [n for n, _, _ in ACTS if not _done(server_log, n)]
        if missing:
            fails.append(f"{case}: acts not done: {missing}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("keptlist", "break", "off")
            _use(p, True)
        except Exception:  # noqa: BLE001 - the client may be gone
            pass
    return fails


def run_lazymouse(case, golden, odh, Probe, ProbeError, server_log):
    """The mouse map is left out of frames while nobody asks for it, and is right when somebody does.
    LAZYMOUSE_BREAK=1 answers from the old map and should fail."""
    p = Probe("odprobe", timeout=15)
    odh("scene", "keptlist", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    acts = ["jump", "plane", "group", "target", "maptext", "many", "eyeeast", "overlayadd", "new", "eyewest", "wall"]
    try:
        p.wait_ready()
        settled(p)
        _use(p, True, True)
        p.send("lazymouse", "break", "on" if os.environ.get("LAZYMOUSE_BREAK") == "1" else "off")
        p.send("lazymouse", "reset")
        for act in acts:
            time.sleep(0.4)  # The mouse was last used over 0.25 s ago
            a = p.send("lazymouse")
            p.command(f"act {act}")
            _wait_done(server_log, act)
            time.sleep(0.3)
            p.framewatch(5)
            b = p.send("lazymouse")
            if b["drawn"] > a["drawn"] or b["left"] - a["left"] < 5:
                fails.append(f"{case}: {act}: {b['drawn'] - a['drawn']} mouse maps drawn, {b['left'] - a['left']} left out with the mouse still")
            late = p.pickgrid(8, 8, 472, 472, 24)
            c = p.send("lazymouse")
            if c["late"] - b["late"] < 1:
                fails.append(f"{case}: {act}: the question drew no mouse map")
            p.set_cvar("opendream.lazy_mouse_map", "false")
            p.framewatch(3)
            eager = p.pickgrid(8, 8, 472, 472, 24)
            p.set_cvar("opendream.lazy_mouse_map", "true")
            wrong = sum(x != y for x, y in zip(late, eager))
            if wrong or len(late) != len(eager) or len(set(late)) < 3:
                fails.append(f"{case}: {act}: {wrong} of {len(late)} points give another atom, {len(set(late))} names")
        now = p.send("lazymouse")
        print(f"  {case}: {now['left']} left out, {now['late']} drawn late, {now['checks']} compared, {now['differ']} differ")
        if now["differ"] or now["checks"] < len(acts):
            fails.append(f"{case}: {now['differ']} of {now['checks']} late mouse maps differ: {now['last']}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("lazymouse", "break", "off")
            _use(p, True)
        except Exception:  # noqa: BLE001 - the client may be gone
            pass
    return fails


# Which changes go unnoticed when a source's notices are dropped. A state also tells about its new look, and a deleted
# atom is moved away first, so those are dropped together.
DROPS = [
    ("look,state", "overlayadd"), ("move", "jump"), ("removed,move", "del"), ("image", "objimage"), ("flick", "objflick"),
    ("particles", "particles"), ("tile", "turfnew"), ("tile", "turfimage"),
]


def run_changedrop(case, golden, odh, Probe, ProbeError, server_log):
    """Drops the notices of one source at a time, and expects the check to find the frames that are wrong"""
    p = Probe("odprobe", timeout=15)
    odh("scene", "keptlist", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        settled(p)
        for source, act in DROPS:
            _use(p, True, True)
            p.send("keptlist", "reset")
            p.framewatch(8)
            clean = p.send("keptlist")
            if clean["differ"]:
                fails.append(f"{case}: {source}: {clean['differ']} frames differ before the act: {clean['last']}")
            p.send("keptlist", "drop", source)
            p.command(f"act {act}")
            _wait_done(server_log, act)
            time.sleep(0.15)
            p.framewatch(10)
            now = p.send("keptlist", "drop", "off")
            print(f"  {case}: no {source} notices, {act}: {now['differ']} of {now['verified']} frames differ")
            if not now["differ"]:
                fails.append(f"{case}: {source}: nothing differs without its notices after {act}")
            # Start over with a list that has everything
            _use(p, False)
            p.framewatch(3)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            p.send("keptlist", "drop", "off")
            _use(p, True)
            p.send("keptlist", "reset")  # KEPT_LIST=1 would count the wrong frames made here
        except Exception:  # noqa: BLE001 - the client may be gone
            pass
    return fails


def run_keptlistcount(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=15)
    odh("scene", "keptlist", 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    keys = ("list_sprites", "loose_sprites", "tiles_skipped", "put_in", "taken_out", "changed_atoms", "changed_tiles",
            "track_lookups", "collects")
    try:
        p.wait_ready()
        _use(p, os.environ.get("KEPTLIST_OLD") != "1")
        settled(p)
        p.framewatch(10)

        def rates(frames):
            a = p.send("keptlist")
            p.framewatch(frames)
            b = p.send("keptlist")
            n = max(1, b["collects"] - a["collects"])
            return {k: (b[k] - a[k]) / n for k in keys}

        still = rates(60)
        p.command("act walkeast")
        moving = rates(40)
        for name, r in (("still", still), ("walking", moving)):
            print(f"  {case}: {name}, a frame: {r['list_sprites']:.0f} sprites from the list, {r['loose_sprites']:.1f} "
                  f"loose, {r['tiles_skipped']:.0f} tiles not looked at, {r['put_in']:.2f} put in, "
                  f"{r['taken_out']:.2f} taken out, {r['changed_atoms']:.2f} atoms and {r['changed_tiles']:.2f} tiles "
                  f"looked at, {r['track_lookups']:.2f} lookups")
        # The eye's mob is always looked at
        if still["changed_atoms"] > 1.5 or still["changed_tiles"] or still["track_lookups"]:
            fails.append(f"{case}: still: {still['changed_atoms']:.2f} atoms, {still['changed_tiles']:.2f} tiles and "
                         f"{still['track_lookups']:.2f} lookups a frame (want only the eye)")
        if still["loose_sprites"] > 40 or still["list_sprites"] < 300 or still["tiles_skipped"] < 180:
            fails.append(f"{case}: still: {still['list_sprites']:.0f} sprites from the list (want 300), "
                         f"{still['loose_sprites']:.0f} loose (at most 40), {still['tiles_skipped']:.0f} tiles not "
                         f"looked at (want 180)")
        if still["put_in"] or still["taken_out"]:
            fails.append(f"{case}: still: the list changed ({still['put_in']:.2f} in, {still['taken_out']:.2f} out)")
        if moving["put_in"] + moving["taken_out"] > 60:
            fails.append(f"{case}: a walking crate changes {moving['put_in'] + moving['taken_out']:.0f} sprites a frame")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            _use(p, True)
        except Exception:  # noqa: BLE001 - the client may be gone
            pass
    return fails
