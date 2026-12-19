"""od_debugger: drives case.dm through OpenDream's debug adapter (see ../../../dap.py).

regress.py calls run(d) instead of its plain server run and compares the returned lines with
golden/od_debugger.txt. Numbers (times, CPU) go to d/dap_report.txt; the golden has only pass/fail words.
Env: DAP_STOP_S (seconds held at a breakpoint, default 5), DAP_CLIENT=1 (a client is connected through the
long stop and must still be there after it).
"""
import ctypes, os, re, sys, time
from ctypes import wintypes
from pathlib import Path

HERE = Path(__file__).resolve().parent
ODH = HERE.parents[2]
sys.path.insert(0, str(ODH))
sys.path.insert(0, str(ODH / "parity"))
import dap as dapmod  # noqa: E402
import odh  # noqa: E402
import procs  # noqa: E402

STOP_S = float(os.environ.get("DAP_STOP_S", "5"))
WITH_CLIENT = os.environ.get("DAP_CLIENT") == "1"


def marks():
    """BP name -> line number in case.dm"""
    out = {}
    for i, line in enumerate((HERE / "case.dm").read_text("utf-8").splitlines(), 1):
        m = re.search(r"// BP:(\w+)", line)
        if m:
            out[m[1]] = i
    return out


def cpu_seconds(pid):
    k = ctypes.windll.kernel32
    h = k.OpenProcess(0x1000, False, pid)
    if not h:
        return None
    c, e, kt, ut = (wintypes.FILETIME() for _ in range(4))
    k.GetProcessTimes(h, ctypes.byref(c), ctypes.byref(e), ctypes.byref(kt), ctypes.byref(ut))
    k.CloseHandle(h)
    return sum((t.dwHighDateTime << 32 | t.dwLowDateTime) for t in (kt, ut)) / 1e7


class Run:
    def __init__(self, d):
        self.d = d
        self.out = []
        self.report = []
        self.bp = marks()
        self.case_path = str((d / "case.dm").resolve())
        self.dap = dapmod.Dap()
        self.server = None

    def say(self, *parts):
        self.out.append("\t".join(str(p) for p in parts))

    def note(self, text):
        self.report.append(text)

    def check(self, name, ok, detail=""):
        self.say(name, "ok" if ok else "FAIL")
        if not ok or detail:
            self.note(f"{name}: {'ok' if ok else 'FAIL'} {detail}")

    def log_lines(self):
        f = self.d / "regress_od.txt"
        return f.read_text("utf-8", "replace").splitlines() if f.exists() else []

    def wait_log(self, line, timeout=20, count=1):
        deadline = time.time() + timeout
        while time.time() < deadline:
            if self.log_lines().count(line) >= count:
                return True
            time.sleep(0.05)
        return False

    def cmd(self, c):
        tmp = self.d / "cmd.tmp"
        tmp.write_text(c + "\n", "utf-8")
        os.replace(tmp, self.d / "cmd.txt")

    def set_bps(self, *names, **extra):
        """Breakpoints in case.dm on the named marks; extra: name -> dict of condition fields"""
        bps = []
        for n in names:
            b = {"line": self.bp[n]}
            b.update(extra.get(n, {}))
            bps.append(b)
        t0 = time.perf_counter()
        r = self.dap.request("setBreakpoints", {"source": {"path": self.case_path, "name": "case.dm"}, "breakpoints": bps})
        return r["breakpoints"], (time.perf_counter() - t0) * 1000

    def stopped(self, reason, timeout=20):
        e = self.dap.event("stopped", timeout)
        body = e["body"]
        if body["reason"] != reason:
            raise dapmod.DapError(f"stopped for {body['reason']}, wanted {reason}")
        return body

    def top(self, body):
        frames = self.dap.request("stackTrace", {"threadId": body["threadId"]})["stackFrames"]
        return frames

    def frame_vars(self, frame):
        scopes = self.dap.request("scopes", {"frameId": frame["id"]})["scopes"]
        out = {}
        for s in scopes:
            if s["name"] == "Globals":
                continue
            for v in self.dap.request("variables", {"variablesReference": s["variablesReference"]})["variables"]:
                out[v["name"]] = v
        return out

    def where(self, frame):
        line = frame.get("line")
        label = next((k for k, v in self.bp.items() if v == line), str(line))
        name = frame["name"].split(" ")[0].rsplit("/", 1)[-1]
        return f"{name}:{label}"

    def evaluate(self, expr, frame):
        r = self.dap.request("evaluate", {"expression": expr, "frameId": frame["id"], "context": "watch"}, ok=False)
        return r["body"]["result"] if r.get("success") else "error"

    def go(self):
        dap = self.dap
        js = self.d / "scene.json"
        args = [str(odh.OD / "bin/Content.Server/OpenDreamServer.exe"), *odh.LOCAL_ONLY,
                "--cvar", f"net.port={procs.OD_PORT}", "--cvar", f"opendream.topic_port={procs.OD_TOPIC}",
                "--cvar", f"opendream.debug_adapter_launched={dap.port}"]
        self.server = odh.spawn(args, self.d / "server_od.log", self.d)
        procs.started(self.server)
        dap.accept(120)

        caps = dap.request("initialize", {"adapterID": "opendream", "linesStartAt1": True, "columnsStartAt1": True,
                                          "pathFormat": "path"})
        filters = caps.get("exceptionBreakpointFilters") or []
        self.check("runtime filter off by default",
                   [(f["filter"], f.get("default")) for f in filters] == [("runtimes", False)], str(filters))
        dap.event("initialized")
        t0 = time.perf_counter()
        dap.request("launch", {"json_path": str(js)}, timeout=120)
        self.note(f"launch (json load + breakpoint tables): {(time.perf_counter() - t0) * 1000:.0f} ms")

        # Before start: a breakpoint, the default exception filters (none), then the world starts
        bps, ms = self.set_bps("outer_call", "busy_loop")
        self.note(f"setBreakpoints before start: {ms:.1f} ms")
        self.check("breakpoints verified", all(b.get("verified") for b in bps), str(bps))
        dap.request("setExceptionBreakpoints", {"filters": []})
        dap.request("configurationDone")
        dap.event("$opendream/ready", 120)
        self.set_bps("outer_call")  # busy_loop was only to check a second verified line

        # Breakpoint, stack, variables, evaluate
        self.cmd("outer")
        body = self.stopped("breakpoint")
        frames = self.top(body)
        self.say("stop", self.where(frames[0]), "frames", " < ".join(self.where(f).split(":")[0] for f in frames))
        src = frames[0].get("source", {}).get("path", "")
        self.check("frame source is case.dm", Path(src).resolve() == Path(self.case_path), src)
        v = self.frame_vars(frames[0])
        self.say("vars", " ".join(f"{k}={v[k]['value']}" for k in ("n", "total") if k in v), "t has ref",
                 v.get("t", {}).get("variablesReference", 0) > 0)
        tvars = {x["name"]: x for x in dap.request("variables", {"variablesReference": v["t"]["variablesReference"]})["variables"]}
        items = dap.request("variables", {"variablesReference": tvars["items"]["variablesReference"]})["variables"]
        self.say("t.name", tvars["name"]["value"], "t.items", ",".join(x["value"] for x in items))
        for e in ("n", "t.name", "t.items[3]", "n == 5", "n > 7", "!total", "nosuch"):
            self.say("eval", e, self.evaluate(e, frames[0]))

        # Stepping
        t0 = time.perf_counter()
        dap.request("stepIn", {"threadId": body["threadId"]})
        body = self.stopped("step")
        step_ms = (time.perf_counter() - t0) * 1000
        frames = self.top(body)
        self.say("stepIn", self.where(frames[0]), "depth", len(frames))
        dap.request("next", {"threadId": body["threadId"]})
        body = self.stopped("step")
        frames = self.top(body)
        self.say("next", self.where(frames[0]), "x", self.evaluate("x", frames[0]))
        dap.request("stepOut", {"threadId": body["threadId"]})
        body = self.stopped("step")
        frames = self.top(body)
        self.say("stepOut", self.where(frames[0]), "total", self.evaluate("total", frames[0]))
        dap.request("next", {"threadId": body["threadId"]})
        body = self.stopped("step")
        self.say("next", self.where(self.top(body)[0]))
        self.note(f"stepIn round trip: {step_ms:.1f} ms")
        dap.request("continue", {"threadId": body["threadId"]})
        self.check("outer result", self.wait_log("outer\t111"))

        # A breakpoint set while the world runs; then all cleared
        _, ms = self.set_bps("outer_call", "inner_first")
        self.note(f"setBreakpoints while running: {ms:.1f} ms")
        self.cmd("outer")
        body = self.stopped("breakpoint")
        a = self.where(self.top(body)[0])
        dap.request("continue", {"threadId": body["threadId"]})
        body = self.stopped("breakpoint")
        b = self.where(self.top(body)[0])
        dap.request("continue", {"threadId": body["threadId"]})
        self.say("set while running", a, b)
        self.set_bps()
        self.cmd("outer")
        self.check("cleared: no stop", self.wait_log("outer\t111", count=3) and dap.no_event("stopped", 0.3))

        # Conditional and hit count breakpoints, a log point
        self.set_bps("inner_first", "inner_return",
                     inner_first={"condition": "a == 7"}, inner_return={"logMessage": "x is {x}"})
        self.cmd("cond")
        body = self.stopped("breakpoint")
        frames = self.top(body)
        self.say("condition stop", self.where(frames[0]), "a", self.evaluate("a", frames[0]))
        dap.request("continue", {"threadId": body["threadId"]})
        self.check("condition result", self.wait_log("cond\t26"))
        self.say("log points", ",".join(x.strip() for x in dap.outputs if x.startswith("x is")))
        self.set_bps("inner_first", inner_first={"hitCondition": "2"})
        self.cmd("cond")
        body = self.stopped("breakpoint")
        frames = self.top(body)
        self.say("hit count stop", "a", self.evaluate("a", frames[0]))
        dap.request("continue", {"threadId": body["threadId"]})
        self.wait_log("cond\t26", count=2)
        self.set_bps()

        # Function breakpoint
        dap.request("setFunctionBreakpoints", {"breakpoints": [{"name": "/proc/dbg_inner"}]})
        self.cmd("outer")
        body = self.stopped("function breakpoint")
        self.say("function breakpoint", self.where(self.top(body)[0]))
        dap.request("setFunctionBreakpoints", {"breakpoints": []})
        dap.request("continue", {"threadId": body["threadId"]})
        self.wait_log("outer\t111", count=4)

        # Step over a sleep: the step stops on the next line when the proc wakes, ticks later
        self.set_bps("before_sleep")
        self.cmd("sleepstep")
        body = self.stopped("breakpoint")
        self.set_bps()
        lines = []
        for _ in range(2):
            dap.request("next", {"threadId": body["threadId"]})
            body = self.stopped("step")
            frames = self.top(body)
            lines.append(f"{self.where(frames[0])} a={self.evaluate('a', frames[0])}")
        self.say("step over sleep", " -> ".join(lines))
        dap.request("continue", {"threadId": body["threadId"]})
        self.check("sleepstep result", self.wait_log("sleepstep\t2"))

        # Runtime errors: off (no stop), on (stop with the message and the stack), off again
        self.cmd("runtime")
        self.check("runtime off: no stop", self.wait_log("runtime\tafter") and dap.no_event("stopped", 0.2))
        dap.request("setExceptionBreakpoints", {"filters": ["runtimes"]})
        self.cmd("runtime")
        body = self.stopped("exception")
        frames = self.top(body)
        info = dap.request("exceptionInfo", {"threadId": body["threadId"]})
        v = self.frame_vars(frames[0])
        self.say("runtime stop", self.where(frames[0]), "L", v.get("L", {}).get("value"), "info has message",
                 bool(info.get("description")), "info has stack", "dbg_runtime" in (info.get("details") or {}).get("stackTrace", ""))
        self.note(f"exceptionInfo: {info}")
        dap.request("continue", {"threadId": body["threadId"]})
        self.check("runtime on: proc ended", self.wait_log("runtime\tafter", count=2) and "not reached\t1" not in self.log_lines())
        dap.request("setExceptionBreakpoints", {"filters": []})
        self.cmd("runtime")
        self.check("runtime off again: no stop", self.wait_log("runtime\tafter", count=3) and dap.no_event("stopped", 0.2))

        # Breakpoint in spawn()ed code
        self.set_bps("spawned")
        self.cmd("spawnbp")
        body = self.stopped("breakpoint")
        frames = self.top(body)
        self.say("spawned stop", self.where(frames[0]), "v", self.evaluate("v", frames[0]))
        dap.request("continue", {"threadId": body["threadId"]})
        self.check("spawned result", self.wait_log("spawned\t42"))
        self.set_bps()

        # Pause in a busy DM loop (the tick never ends, so only the per-instruction hook can stop it)
        self.cmd("busy")
        self.wait_log("busy\tstart")
        time.sleep(0.3)
        t0 = time.perf_counter()
        dap.request("pause", {"threadId": 0})
        body = self.stopped("pause", 10)
        pause_ms = (time.perf_counter() - t0) * 1000
        frames = self.top(body)
        self.say("pause in busy loop", self.where(frames[0]).split(":")[0])
        self.note(f"pause to stopped in a busy loop: {pause_ms:.1f} ms")
        dap.request("continue", {"threadId": body["threadId"]})
        self.check("busy loop ended", self.wait_log("busy\tend"))

        # Long stop with sleepers in flight: no CPU, no catch-up, sleepers and a client survive
        if WITH_CLIENT:
            client = odh.spawn([str(odh.OD / "bin/Content.Client/OpenDreamClient.exe"), "--connect", "--connect-address",
                                f"udp://127.0.0.1:{procs.OD_PORT}", *odh.NO_FILE_LOG], self.d / "client_od.log", self.d)
            procs.started(client)
            self.check("client logged in", self.wait_log("login\t1", 180))
        self.set_bps("time_stop")
        self.cmd("sleepstop")
        body = self.stopped("breakpoint")
        server = odh.server_pid(self.server)  # the host's server child
        cpu0, w0 = cpu_seconds(server), time.time()
        # Each half second. .NET's tiered JIT goes on with the busy loop's hot code after the stop begins: 10-30%
        # of a core in the first second and one burst of about 80 ms near 3 s (none of it with
        # DOTNET_TieredCompilation=0, the same with and without a console). That is no cost of the stop, so the check
        # is on the half seconds without the two largest: a loop that wakes all through the stop raises them, two
        # bursts do not. Process times come in 15.6 ms steps (3.1% of a half second).
        samples = []
        while time.time() - w0 < STOP_S:
            time.sleep(0.5)
            samples.append((time.time(), cpu_seconds(server)))
        threads = dap.request("threads")["threads"]  # served while stopped
        cpu = (cpu_seconds(server) - cpu0) / (time.time() - w0)
        halves, last = [], (w0, cpu0)
        for t, c in samples:
            halves.append(round((c - last[1]) / (t - last[0]) * 100, 1))
            last = (t, c)
        rest = sorted(halves)[:-2]
        steady = sum(rest) / max(1, len(rest))
        self.note(f"server CPU while stopped {STOP_S:.0f} s: {cpu * 100:.2f}% of one core, {steady:.2f}% without the two "
                  f"largest half seconds; each 0.5 s {halves}; threads {threads}")
        self.check("no CPU while stopped", steady < 2.5 and cpu < 0.08, f"{steady:.2f}% steady, all {cpu * 100:.2f}%")
        dap.request("continue", {"threadId": body["threadId"]})
        self.set_bps()
        self.check("sleepers woke", all(self.wait_log(f"woke\t{i}") for i in (1, 2, 3)))
        self.wait_log("cmd done\tsleepstop")
        t = (self.d / "dap_time.txt").read_text("utf-8").split("\t") if (self.d / "dap_time.txt").exists() else ["", "999", "0"]
        game_ds, real_ds = float(t[1]), float(t[2])
        self.note(f"across the stop: world.time +{game_ds} ds, real +{real_ds} ds")
        self.check("no catch-up after the stop", game_ds <= 10 and real_ds >= STOP_S * 10 - 5, f"{game_ds} / {real_ds}")
        if WITH_CLIENT:
            self.check("client still connected", "logout\t1" not in self.log_lines() and "clients\t1" in self.log_lines()
                       and odh.alive(client))
        keepup = (self.d / "server_od.log").read_text("utf-8", "replace").count("Cannot keep up")
        self.note(f"'Cannot keep up' warnings: {keepup}")

        # Disconnect ends the launched server
        dap.request("disconnect", {"terminateDebuggee": True})
        t0 = time.time()
        while odh.alive(self.server) and time.time() - t0 < 20:
            time.sleep(0.1)
        self.check("server exits on disconnect", not odh.alive(self.server), f"{time.time() - t0:.1f} s")


def run(d):
    r = Run(d)
    try:
        r.go()
    except Exception as e:  # a failed wait: report what came last
        r.say("ERROR", type(e).__name__, str(e).split("\n")[0])
        r.note("".join(f"{t:.3f} {k} {m}\n" for t, k, m in r.dap.log[-30:]))
    finally:
        r.dap.close()
        (d / "dap_report.txt").write_text("\n".join(r.report) + "\n", "utf-8")
        for line in r.report:
            print("  " + line.split("\n")[0][:200])
    return r.out
