"""PERF-44: the client's frame cost when a /tg/ blast arrives (icon files, looks)."""
import os
import time


def run_bigicons(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/bigicons: four new icon files of one 2048x2048 sheet each come in one tick (a fresh disk cache, so
    nothing is loaded before). The main thread may spend at most 12 ms a sheet (16 MB) on its upload (frames are
    printed too). Before: each file needed a new 4096x4096 atlas page, and a new page was cleared by uploading 64 MB of zeros on
    the main thread: 17.5 ms a sheet; after (only the sheet and its ring): 8 ms. BIGICONS_CVARS: more client
    cvars."""
    p = Probe("odprobe", timeout=30)
    cache = f"RscCacheBig{int(time.time())}"
    extra = sum((["--cvar", c] for c in filter(None, os.environ.get("BIGICONS_CVARS", "").split(","))), [])
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar,
        "--cvar", f"opendream.rsc_cache={cache}", *extra)
    log = server_log()
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        time.sleep(2)  # the preload of the four files (about 85 KB) is done long before
        p.send("dips", "on", "20", "1.6")
        before_iv = p.send("dips", "intervals").get("from", 0)
        time.sleep(1)
        quiet = p.send("dips", "intervals", before_iv).get("intervals", [])
        start_iv = before_iv + len(quiet)
        print(f"  {case}: the second before: {len(quiet)} frames, longest {max(quiet, default=0)} ms")
        start = log.stat().st_size
        atlas0 = p.send("coloratlas", "get")
        p.command("bigicons")
        end = time.time() + 10
        while time.time() < end and "BIGICONS made" not in log.read_bytes()[start:].decode("utf-8", "replace"):
            time.sleep(0.1)
        time.sleep(2)
        iv = p.send("dips", "intervals", start_iv).get("intervals", [])
        dips = p.send("dips", "get").get("dips", [])
        p.send("dips", "off")
        atlas1 = p.send("coloratlas", "get")
        sheets = atlas1["dmi_sheets"] - atlas0["dmi_sheets"]
        pages = atlas1["dmi_pages"] - atlas0["dmi_pages"]
        upload = atlas1["dmi_upload_ms"] - atlas0["dmi_upload_ms"]
        print(f"  {case}: {sheets} sheets on {pages} new atlas pages, {upload:.1f} ms of uploads on the main thread")
        if sheets < 4:
            fails.append(f"{case}: only {sheets} of 4 sheets placed")
        elif upload / sheets > 12:
            fails.append(f"{case}: {upload / sheets:.1f} ms of uploads a 2048x2048 sheet, want at most 12")
        worst = max(iv, default=0)
        keys = ("dmi_upload_ticks", "res_make DMIResource_us", "dmi_decode_main_ticks", "input_tasks_us")
        sums = {k: sum(d["c"].get(k, 0) for d in dips) for k in keys}
        print(f"  {case}: {len(iv)} frames, longest {worst} ms, over 33 ms {sum(1 for x in iv if x > 33)}; "
              f"in dips {sums}")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_lookchurn(case, golden, odh, Probe, ProbeError, server_log):
    """scenes/lookchurn: 60 atoms of 20 overlays each change alpha each tick for 3 s (a /tg/ blast's state burst:
    2-4k new looks a frame). Bytes allocated by state apply per updated entity (game state recorder) and overlay
    icons made per icon update must stay low. Before: each new look of an atom made all its overlay icons again
    (DreamIcon.UpdateIcon), though the overlays were the same."""
    p = Probe("odprobe", timeout=30)
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    log = server_log()
    fails = []
    try:
        p.wait_ready()
        p.set_cvar("opendream.perf_display", 0)
        time.sleep(1)
        p.send("states", "on")
        n0 = p.send("states")["count"]
        s0 = p.send("status")
        start = log.stat().st_size
        p.command("churn 3")
        end = time.time() + 10
        while time.time() < end and "CHURN end" not in log.read_bytes()[start:].decode("utf-8", "replace"):
            time.sleep(0.1)
        time.sleep(0.5)
        s1 = p.send("status")
        recs = p.send("states", "get", n0)["states"]
        p.send("states", "off")
        # Fields: tick t entities created entered updated ... alloc (index 21)
        t = {"updated": sum(r[5] for r in recs), "alloc": sum(r[21] for r in recs)}
        updated = max(1, t["updated"])
        updates = max(1, s1["icon_updates"] - s0["icon_updates"])
        made = s1["overlay_icons_made"] - s0["overlay_icons_made"]
        per_update = t["alloc"] / updated
        print(f"  {case}: {len(recs)} states, {t['updated']} entity updates, {t['alloc'] / 1e6:.1f} MB allocated in apply "
              f"({per_update:.0f} B an update), {updates} icon updates, {made} overlay icons made "
              f"({made / updated:.1f} an entity update)")
        if made / updated > 2:
            fails.append(f"{case}: {made / updated:.1f} overlay icons made a look change, want at most 2")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
