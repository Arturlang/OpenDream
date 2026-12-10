"""Client case shuttlelines (scenes/shuttlelines, SHUTTLE-10): lines, bullets, throws and walk_to across a flying
ship's hull, on the server. Ship pose (19, 20, a): at 0 degrees ship x = host x + 4, the hole at host 16,20."""
from shuttle_cases import fly_log, wait_log


def ask(p, verb, prefix, timeout=6):
    mark = len(fly_log(0))
    p.command(verb)
    got = wait_log(prefix, mark, timeout)
    return dict(part.partition("=")[::2] for part in got) if got else None


def expect(fails, case, label, got, want):
    if got is None:
        fails.append(f"{case}: {label}: no answer")
        return
    for k, v in want.items():
        if got.get(k) != v:
            fails.append(f"{case}: {label}: {k}={got.get(k)}, want {v}")


LINES_0 = {
    "see_out": "1", "see_in": "1", "see_wall": "0", "see_wall_back": "0", "see_airlock": "0", "see_hull": "0",
    "see_hole": "1", "step_out": "15,20,1", "step_in": "20,20,2", "step_hull": "20,21,2", "step_turf": "16,20,1",
    "loc_hull": "22,20,2", "loc_off": "6,10,1", "off": "-2,0", "dir": "8", "dir_back": "4",
}


def run_shuttlelines(case, golden, odh, Probe, ProbeError):
    p = Probe("odprobe", timeout=10)
    odh("scene", "shuttlelines", 624, 647, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []
    try:
        p.wait_ready()
        p.command("pose 19 20 0")
        got = ask(p, "lines", "lines")
        print(f"  {case}: 0 deg lines {got}")
        expect(fails, case, "0 deg lines", got, LINES_0)
        # Bullets: out of the hole at a station mob, into the ship's own wall, from the station through the hole
        # at a mob on board, into the station wall
        for args, want in (("21 20 2 15 20 1", {"hit": "front", "at": "15,20,1"}),
                           ("22 22 2 15 20 1", {"hit": "wall", "at": "20,21,2"}),
                           ("15 20 1 24 21 2", {"hit": "aboard", "at": "24,21,2"}),
                           ("12 20 1 24 21 2", {"hit": "wall", "at": "13,20,1"})):
            got = ask(p, f"proj {args}", "proj")
            print(f"  {case}: 0 deg proj {args}: {got}")
            expect(fails, case, f"0 deg proj {args}", got, want)
        for args, want in (("21 20 2 15 20 1", {"hit": "front"}),
                           ("15 19 1 23 20 2", {"hit": "none", "at": "23,20,2"})):
            got = ask(p, f"throw_at {args}", "throw")
            print(f"  {case}: 0 deg throw {args}: {got}")
            expect(fails, case, f"0 deg throw {args}", got, want)
        # walk_to onto the ship through the hole, and off it to the station
        for args, z in (("14 21 1 23 21 2 0", "2"), ("24 19 2 14 22 1 0", "1")):
            got = ask(p, f"chase {args}", "chase")
            print(f"  {case}: 0 deg chase {args}: {got}")
            expect(fails, case, f"0 deg chase {args}", got, {"dist": "1"})
            if got and got.get("at", "").split(",")[-1] != z:
                fails.append(f"{case}: chase {args}: ends at {got.get('at')}, want z {z}")

        # A quarter turn: the hole faces host south (host 19,17). Dirs are in the frame of the first atom.
        p.command("pose 19 20 90")
        got = ask(p, "lines", "lines")
        print(f"  {case}: 90 deg lines {got}")
        expect(fails, case, "90 deg lines", got, {"dir": "5", "dir_back": "6", "off": "2,4"})
        got = ask(p, "throw_at 21 20 2 19 15 1", "throw")
        print(f"  {case}: 90 deg throw: {got}")
        expect(fails, case, "90 deg throw", got, {"hit": "none", "at": "19,15,1"})
        got = ask(p, "proj 21 20 2 19 15 1", "proj")
        print(f"  {case}: 90 deg proj: {got}")
        if not got or got.get("last", "").split(",")[-1] != "1" or float(got.get("dev", 9)) > 0.3:
            fails.append(f"{case}: 90 deg proj: {got}, want out on the station level, off the line <= 0.3")
        got = ask(p, "chase 21 20 2 19 15 1 1", "chase")
        print(f"  {case}: 90 deg walk_towards: {got}")
        expect(fails, case, "90 deg walk_towards", got, {"dist": "1"})

        # 30 degrees: a bullet from the station through the turned hull stays on its world line
        p.command("pose 19 20 30")
        got = ask(p, "proj 14 17 1 24 21 2", "proj")
        print(f"  {case}: 30 deg proj: {got}")
        if not got or got.get("hit") == "none" or float(got.get("dev", 9)) > 0.3:
            fails.append(f"{case}: 30 deg proj: {got}, want a hit, off the line <= 0.3")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
