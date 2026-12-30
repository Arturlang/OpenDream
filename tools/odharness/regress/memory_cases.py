"""Client case memtools (scenes/memtools, TOOLS-97): the admin memory windows (od_memory_tools.dm, the file games copy)
and the od_memory procs on the real map and link, where the unit tests have dummies."""
import re
import time
from pathlib import Path

SCENE = Path(__file__).resolve().parent.parent / "scenes" / "memtools"
WANT = {"turfs": "49", "grown": "81", "shrunk": "49", "sum": "0", "movables": "1 1 1",
        "client": "1 entities 1 sent 1 missing none"}
ROW = ("(function(t){var r=[].slice.call(document.querySelectorAll('tbody tr')).filter(function(r){"
       "return r.cells[0].textContent==t})[0];return r?[].slice.call(r.cells).map(function(c){return c.textContent})"
       ".join(' '):'none'})('%s')")

LINK = "[].filter.call(document.links,function(a){return a.textContent.indexOf('%s')==0})[0].click()"


def run_memtools(case, golden, odh, Probe, ProbeError, server_log):
    p = Probe("odprobe")
    odh("scene", case, 400, 400, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def page(window, expr, want, secs=10):
        """Asks the page until its answer matches; the last answer"""
        end, got = time.time() + secs, ""
        while time.time() < end:
            try:
                got = p.js_eval(window, expr, timeout=2)
                if re.fullmatch(want, got):
                    return got
            except ProbeError as e:
                got = str(e)
            time.sleep(0.1)
        fails.append(f"{case}: {window}: {got!r}, want {want}")
        return got

    try:
        p.wait_ready()
        end = time.time() + 20
        lines = {}
        while time.time() < end and "ready" not in lines:
            text = server_log().read_text("utf-8", "replace")
            lines = dict(re.findall(r"MEMTOOLS (\w+)=(.*)", text))
            time.sleep(0.1)
        print(f"  {case}: {lines}")
        for name, want in WANT.items():
            if lines.get(name, "").strip() != want:
                fails.append(f"{case}: {name} is {lines.get(name)}, want {want}")

        p.command("memory-stats")
        page("od_memory_stats", ROW % "Turfs", "Turfs 49")
        page("od_memory_stats", ROW % "Private bytes, MB", r"Private bytes, MB \d+(\.\d+)?")
        p.command("memory-by-type")
        page("od_memory_types", ROW % "/turf/floor", "/turf/floor 49")
        # The links: sizes, and the filter's form
        p.js_eval("od_memory_types", "[].filter.call(document.links,function(a){return a.textContent=='Measure Sizes'})[0].click()")
        page("od_memory_types", ROW % "/turf/floor", r"/turf/floor 49 [\d.]+ [\d.]+")
        p.js_eval("od_memory_types", "(function(f){f.elements['filter'].value='/turf';f.submit()})(document.forms[0])")
        page("od_memory_types", "document.querySelectorAll('tbody tr').length", "1")

        p.command("list-makers")
        page("od_memory_list_makers", "/Not started/.test(document.body.textContent)", "true")
        p.js_eval("od_memory_list_makers", LINK % "Start")
        page("od_memory_list_makers", "/Running for/.test(document.body.textContent)", "true")
        p.command("list-holders")
        page("od_memory_list_holders", ROW % "global.scene_leaks", r"global.scene_leaks 1 0 1 [\d.]+")
        # Mark Lists opens an input window, so a verb of the scene makes the mark instead
        p.command("mark-lists")
        time.sleep(0.2)
        p.command("leak")
        time.sleep(0.2)
        p.command("list-makers")
        page("od_memory_list_makers", ROW % "/mob/verb/leak", r"/mob/verb/leak \S*scene.dm:\d+ 25 50 [\d.]+")
        p.js_eval("od_memory_list_makers", LINK % "Since lists")
        page("od_memory_list_makers", ROW % "/mob/verb/leak", r"/mob/verb/leak \S*scene.dm:\d+ 25 25 0 [\d.]+")
        p.command("list-holders")
        page("od_memory_list_holders", ROW % "/obj/leaky.leaked", r"/obj/leaky.leaked 25 0 50 [\d.]+")
        p.js_eval("od_memory_list_holders", LINK % "Since lists")
        page("od_memory_list_holders", ROW % "/obj/leaky.leaked", r"/obj/leaky.leaked 25 25 0 [\d.]+")
        p.js_eval("od_memory_list_holders", "(function(f){f.elements['filter'].value='/obj';f.submit()})(document.forms[0])")
        page("od_memory_list_holders", "document.querySelectorAll('tbody tr').length", "1")
        p.js_eval("od_memory_list_makers", LINK % "Stop")
        page("od_memory_list_makers", "/Not started/.test(document.body.textContent)", "true")
        p.command("memory-growth")
        page("od_memory_growth", ROW % "/obj/leaky", r"/obj/leaky 25 26 1")
        p.command("proc-times")
        page("od_memory_procs", "document.links.length", "3")
        p.js_eval("od_memory_procs", "document.links[0].click()")
        time.sleep(0.5)
        p.js_eval("od_memory_procs", "document.links[1].click()")
        page("od_memory_procs", "/Stopped after/.test(document.body.textContent)", "true")
        p.command("client-traffic")
        page("od_memory_clients", "document.querySelectorAll('tbody tr').length", "1")
        log = SCENE / "memtools_out.log"
        text = log.read_text("utf-8", "replace") if log.exists() else ""
        for title in ("Memory Stats", "Memory By Type", "Memory Growth", "Proc Times", "Client Traffic", "List Holders", "List Makers"):
            if title not in text:
                fails.append(f"{case}: no {title} in the log file")

        # Not an admin any more: neither the verb nor a link of an open window does anything
        p.command("admin-off")
        time.sleep(0.3)
        size = log.stat().st_size if log.exists() else 0
        p.command("memory-stats")
        p.js_eval("od_memory_stats", "document.links[0].click()")
        time.sleep(0.7)
        if not log.exists() or log.stat().st_size != size:
            fails.append(f"{case}: a window was made for a client that is no admin")
    except (ProbeError, OSError) as e:
        fails.append(f"{case}: {e}")
    finally:
        (SCENE / "memtools_out.log").unlink(missing_ok=True)
    return fails
