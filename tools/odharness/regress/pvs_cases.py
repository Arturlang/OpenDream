"""Client case pvschurn (scenes/pvschurn, PERF-19): the server's PVS at the view edge and on a big enter.
(a) The player paces 4 tiles to and fro on a level with an obj on every turf: after the first pass no entity leaves
    or comes back (server net.pvs_leave_margin keeps edge chunks; PVS chunks are 16 tiles, the start is placed so a
    chunk centre crosses the full-send distance while pacing: with the margin 0 3840 entities leave and come back).
(b) The player goes to level 2 (three objs a turf): the enter is spread over states (client net.pvs_budget /
    net.pvs_enter_budget), no state over MAX_ENTER entities, all in within MAX_FILL s.
(c) Level 2's objs are made again and entered again: the client allocates at most MAX_BYTES for each new entity
    (probe states alloc; after the first use, so JIT and first loads are out).
(d) No icon file was parsed and decoded on the main thread since the client started (a worker does it; client cvar
    opendream.dmi_decode_async false, e.g. ODH_CLIENT_CVARS=opendream.dmi_decode_async=false, gives the old way).
(e) The client's JIT warm-up (sys.jit_warmup) ran before the level change: done, at least MIN_WARM methods, none
    failed (sys.jit_warmup=false fails). The main thread's JIT in (b) is printed only: 46 methods off, 24 on is too
    near to bound.
Switches: PVSCHURN_MARGIN=N (server margin for (a)), PVSCHURN_BUDGET=NEW,ENTER (client budgets for (b)): the old
values (0; 4096,8192) fail."""
import os
import time

MAX_ENTER = 1100
MAX_FILL = 2.0
MAX_BYTES = 2100  # was 2585 for this scene's objs (live after: nearly all of it)
MIN_WARM = 20000  # 27562 now (engine and content assemblies)
F = ("tick t entities created entered updated detached deleted bytes tile_chunks tiles_changed apply_ms create_ms "
     "depart_ms sort_ms handle_ms init_ms broadphase_ms delete_ms gc_ms").split()


def totals(p):
    return p.send("states")["totals"]


def settle(p, quiet=1.0, limit=20.0):
    """Waits until no entity was created or entered for `quiet` s"""
    end = time.time() + limit
    last, since = None, time.time()
    while time.time() < end:
        t = totals(p)
        key = (t["created"], t["entered"])
        if key != last:
            last, since = key, time.time()
        elif time.time() - since >= quiet:
            return True
        time.sleep(0.1)
    return False


def churn(p, secs):
    p.command("pace 4")
    time.sleep(2.0)  # the first pass brings the far edge in
    a = totals(p)
    time.sleep(secs)
    b = totals(p)
    p.command("halt")
    return {k: b[k] - a[k] for k in ("created", "entered", "detached", "tile_chunks", "bytes")}


def run_pvschurn(case, golden, odh, Probe, ProbeError, server_log):
    p = Probe("odprobe")
    # Server cvars are set at start only (a Tools server takes no console commands from the client)
    margin = os.environ.get("PVSCHURN_MARGIN")
    extra = ["--server-cvar", f"net.pvs_leave_margin={margin}"] if margin is not None else []
    odh("scene", case, 480, 480, "--od-only", "--wait", 0, "--cvar", p.cvar, *extra)
    fails = []
    try:
        p.wait_ready()
        p.send("states", "on")
        if not settle(p):
            return [f"{case}: the scene's load did not settle in 20 s"]
        got = churn(p, 4.0)
        print(f"  {case}: (a) pacing 4 s: {got}")
        moved = got["entered"] + got["detached"] + got["created"]
        if moved:
            fails.append(f"{case}: (a) {got['entered']} entities came back, {got['detached']} left and "
                         f"{got['created']} were made while pacing 4 tiles (want 0: edge chunks kept)")
        if got["bytes"] < 1000:
            fails.append(f"{case}: (a) only {got['bytes']} bytes of states while pacing: the player did not move")

        budget = os.environ.get("PVSCHURN_BUDGET")
        if budget:
            new, enter = budget.split(",")
            p.set_cvar("net.pvs_budget", new)
            p.set_cvar("net.pvs_enter_budget", enter)
            time.sleep(0.3)
        settle(p, 0.5, 5)
        # (e) needs the JIT warm-up over (2-3 s from the client's start), if it is on
        end = time.time() + 15
        while time.time() < end and p.send("states")["jit_warm"]["methods"] and not p.send("states")["jit_warm"]["done"]:
            time.sleep(0.2)
        warm = p.send("states")["jit_warm"]
        n0 = p.send("states")["count"]
        p.command("zgo 2")
        settle(p, 1.0, 10)
        got_b = p.send("states", "get", n0)
        recs = [dict(zip(got_b["fields"].split(), r)) for r in got_b["states"]]

        # (c) bytes for each new entity, after the first use: level 2's objs made again and seen again
        p.command("zgo 1")
        settle(p, 0.5, 5)
        p.command("renew")
        time.sleep(1.0)
        n1 = p.send("states")["count"]
        p.command("zgo 2")
        settle(p, 1.0, 10)
        got_c = p.send("states", "get", n1)
        fields = got_c["fields"].split()
        new_recs = [dict(zip(fields, r)) for r in got_c["states"]]
        new_recs = [r for r in new_recs if r["created"] >= 256]
        decodes = p.send("tilevis", "get")
    except ProbeError as e:
        return fails + [f"{case}: probe: {e}"]
    big = [r for r in recs if r["created"] + r["entered"] > 0]
    if not big:
        return fails + [f"{case}: (b) no entity came in after the level change"]
    most = max(r["created"] + r["entered"] for r in big)
    longest = max(r["apply_ms"] for r in recs)
    fill = big[-1]["t"] - big[0]["t"]
    total = sum(r["created"] + r["entered"] for r in big)
    print(f"  {case}: (b) level change: {total} entities in {len(big)} states over {fill:.2f} s; most in one state "
          f"{most}; longest apply {longest:.1f} ms; per state (in, ms): "
          f"{[(r['created'] + r['entered'], r['apply_ms']) for r in big][:12]}")
    if most > MAX_ENTER:
        fails.append(f"{case}: (b) {most} entities came in one state (want at most {MAX_ENTER}: the enter spread "
                     f"over ticks)")
    if fill > MAX_FILL:
        fails.append(f"{case}: (b) the level took {fill:.2f} s to fill (want at most {MAX_FILL})")

    made = sum(r["created"] for r in new_recs)
    if not made:
        return fails + [f"{case}: (c) no new entities after renew"]
    each = sum(r["alloc"] for r in new_recs) / made
    print(f"  {case}: (c) {made} new entities: {each:.0f} bytes each (create "
          f"{sum(r['alloc_create'] for r in new_recs) / made:.0f}, component states "
          f"{sum(r['alloc_handle'] for r in new_recs) / made:.0f}, start {sum(r['alloc_init'] for r in new_recs) / made:.0f});"
          f" GC in apply {sum(r['gc_ms'] for r in new_recs):.1f} of {sum(r['apply_ms'] for r in new_recs):.1f} ms")
    if each > MAX_BYTES:
        fails.append(f"{case}: (c) {each:.0f} bytes made for each new entity (want at most {MAX_BYTES}: shared event "
                     f"tables, no delegates or empty lists per sprite)")

    jit = sum(r["jit_methods"] for r in big)
    print(f"  {case}: (e) methods compiled on the main thread in the first level change's states: {jit} "
          f"({sum(r['jit_ms'] for r in big):.1f} ms); warm-up {warm}")
    if not warm["done"] or warm["methods"] < MIN_WARM or warm["failed"]:
        fails.append(f"{case}: (e) the JIT warm-up did not run whole before the level change: {warm} (want done, at "
                     f"least {MIN_WARM} methods, 0 failed)")

    main, worker = decodes.get("dmi_decodes_main"), decodes.get("dmi_decodes_worker")
    print(f"  {case}: (d) icon files decoded on the main thread {main}, on workers {worker}")
    if main != 0 or not worker:
        fails.append(f"{case}: (d) {main} icon files decoded on the main thread, {worker} on workers (want 0 and some: "
                     f"the decode is off the frame)")
    return fails
