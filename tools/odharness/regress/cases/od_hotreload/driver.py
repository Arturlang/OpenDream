"""od_hotreload: hot reload of DM code through OpenDream's debug adapter (../../../dap.py).

The driver edits case.dm in the case's out folder, compiles it to hot.json beside the running scene.json and sends
"hotreload". Checks: a changed proc runs at the next call, a sleeping call finishes on its old code, a new global
proc, breakpoints on the moved lines, a held change (a var default) applies nothing and comes in after "reboot",
which makes a new server process that connects again ("$opendream/rebooting", then "$opendream/ready" boot 1).
"""
import os, subprocess, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
ODH = HERE.parents[2]
sys.path.insert(0, str(ODH))
sys.path.insert(0, str(ODH / "parity"))
import dap as dapmod  # noqa: E402
import mkdmi  # noqa: E402
import odh  # noqa: E402
import procs  # noqa: E402
from probe import Probe  # noqa: E402


def colour_pixels_empty():
    return {"red": 0, "blue": 0, "green": 0, "magenta": 0}


def write_icon(path, size, colour):
    """A DMI of one state "a", padded past MsgResourceHash.MinCachedSize so it is hashed at start and sent by hash"""
    mkdmi.write_dmi(str(path), size, size, [("a", colour)])
    data = path.read_bytes()
    pad = mkdmi.chunk(b"tEXt", b"pad\x00" + bytes(65 + i % 26 for i in range(9000)))
    path.write_bytes(data[:-12] + pad + data[-12:])


def colour_pixels(png):
    """Pixels of the four test colours: red, blue, green, magenta"""
    from PIL import Image
    im = Image.open(png).convert("RGB")
    counts = {"red": 0, "blue": 0, "green": 0, "magenta": 0}
    for r, g, b in im.getdata():
        if r > 180 and g < 80 and b < 80:
            counts["red"] += 1
        elif b > 180 and r < 80 and g < 80:
            counts["blue"] += 1
        elif g > 180 and r < 80 and b < 80:
            counts["green"] += 1
        elif r > 180 and b > 180 and g < 80:
            counts["magenta"] += 1
    return counts


class Run:
    def __init__(self, d):
        self.d = d
        self.out = []
        self.report = []
        self.case = d / "case.dm"
        self.dap = dapmod.Dap()
        self.server = None
        self.client = None
        self.probe = Probe("odhotreload", timeout=20)

    def say(self, *parts):
        self.out.append("\t".join(str(p) for p in parts))

    def note(self, text):
        self.report.append(text)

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

    def last(self, name, timeout=20, count=1):
        """The value of the count-th line called name"""
        deadline = time.time() + timeout
        while time.time() < deadline:
            values = [x.split("\t", 1)[1] for x in self.log_lines() if x.startswith(name + "\t")]
            if len(values) >= count:
                return values[count - 1]
            time.sleep(0.05)
        return "(none)"

    def wait_client_connections(self, count, timeout=20):
        log = self.d / "client_od.log"
        deadline = time.time() + timeout
        while time.time() < deadline:
            if log.read_text("utf-8", "replace").count("Status changed to Connected") >= count:
                return
            time.sleep(0.05)
        raise RuntimeError("the client did not connect to the new server")

    def cmd(self, c, count):
        tmp = self.d / "cmd.tmp"
        tmp.write_text(c + "\n", "utf-8")
        tmp.replace(self.d / "cmd.txt")
        return self.wait_log(f"cmd done\t{c}", count=count)

    def edit(self, mark, new_line):
        lines = self.case.read_text("utf-8").splitlines()
        lines = [new_line if line.rstrip().endswith(f"// MARK:{mark}") else line for line in lines]
        self.case.write_text("\n".join(lines) + "\n", "utf-8")

    def line_of(self, mark):
        for i, line in enumerate(self.case.read_text("utf-8").splitlines(), 1):
            if line.rstrip().endswith(f"// MARK:{mark}"):
                return i
        return 0

    def reload(self):
        t0 = time.perf_counter()
        p = subprocess.run([str(odh.OD / "bin/DMCompiler/DMCompiler.exe"), "--suppress-unimplemented", "--var-locations",
                            "--output", str(self.d / "hot.json"), "scene.dme"], cwd=self.d, capture_output=True, text=True,
                           encoding="utf-8", errors="replace")
        compile_ms = (time.perf_counter() - t0) * 1000
        if p.returncode != 0:
            raise RuntimeError("compile failed: " + p.stdout[-400:])
        t0 = time.perf_counter()
        body = self.dap.request("hotreload", {"json": str(self.d / "hot.json")}, timeout=60)
        self.note(f"compile {compile_ms:.0f} ms, hotreload request {(time.perf_counter() - t0) * 1000:.0f} ms, server ms {body.get('ms')}")
        self.note(f"hotreload body: {body}")
        return body

    def pixels(self):
        """Red and blue pixels of one frame the client drew"""
        c = self.colours()
        return c["red"], c["blue"]

    def colours(self):
        dump = self.probe.dir / "framedump"
        for f in dump.glob("*.png"):
            f.unlink()
        self.probe.framedump(1, 1)
        frames = sorted(dump.glob("*.png"))
        return colour_pixels(frames[-1]) if frames else colour_pixels_empty()

    def setup(self, first):
        dap = self.dap
        dap.request("initialize", {"adapterID": "opendream", "linesStartAt1": True, "columnsStartAt1": True, "pathFormat": "path"})
        dap.event("initialized")
        if not first:
            # The client often reconnects before the debugger asks for the game, so force that order here
            self.wait_client_connections(2)
        dap.request("launch", {"json_path": str(self.d / "scene.json")}, timeout=120)
        dap.request("setExceptionBreakpoints", {"filters": []})
        dap.request("configurationDone")
        ready = dap.event("$opendream/ready", 120)["body"]
        self.say("ready", "boot", ready.get("boot"), "json is scene.json",
                 Path(ready.get("json") or "").resolve() == (self.d / "scene.json").resolve())

    def go(self):
        dap = self.dap
        args = [str(odh.OD / "bin/Content.Server/OpenDreamServer.exe"), *odh.LOCAL_ONLY,
                "--cvar", f"net.port={procs.OD_PORT}", "--cvar", f"opendream.topic_port={procs.OD_TOPIC}",
                "--cvar", f"opendream.debug_adapter_launched={dap.port}"]
        self.server = odh.spawn(args, self.d / "server_od.log", self.d)
        procs.started(self.server)
        dap.accept(120)
        self.setup(True)
        self.client = odh.spawn([str(odh.OD / "bin/Content.Client/OpenDreamClient.exe"), "--connect", "--connect-address",
                                 f"udp://127.0.0.1:{procs.OD_PORT}", *odh.NO_FILE_LOG, "--cvar", self.probe.cvar],
                                self.d / "client_od.log", self.d)
        procs.started(self.client)
        self.say("client logged in", self.wait_log("login\t1", 120))
        self.probe.wait_ready()
        red, _ = self.pixels()
        self.say("old icon drawn", red > 0)

        # Soon after start, with the client there all the time: a small icon replaced by a file with an old write
        # time (what a copy, a checkout or an unzip leaves), saved alone
        small = self.d / "hr_small.dmi"
        mkdmi.write_dmi(str(small), 32, 32, [("a", (255, 0, 255, 255))])
        os.utime(small, (1577836800, 1577836800))
        body = self.reload()
        self.say("small icon alone", "applied", body.get("applied"), "resources", body.get("counts", {}).get("resources"))
        c = {}
        deadline = time.time() + 15
        while time.time() < deadline:
            c = self.colours()
            if c["magenta"] > 0 and c["green"] == 0:
                break
            time.sleep(0.3)
        self.note(f"small icon pixels: {c}")
        self.say("small icon drawn", c.get("magenta", 0) > 0 and c.get("green", 1) == 0)

        self.cmd("value", 1)
        self.say("value", self.last("value"))
        self.cmd("sleep", 1)  # sleeps 50 ticks, then logs with its old code

        # Bodies changed, a new global proc, two lines added above everything
        self.edit("value", '\treturn "new" + hr_extra() // MARK:value')
        self.edit("sleeper", '\tregress_log("sleeper", "new") // MARK:sleeper')
        text = self.case.read_text("utf-8")
        self.case.write_text("// edited\n// edited\n" + text + '\n/proc/hr_extra()\n\treturn "!"\n', "utf-8")
        body = self.reload()
        counts = body.get("counts", {})
        self.say("reload", "applied", body.get("applied"), "procs", counts.get("procs"), "added", counts.get("procsAdded"),
                 "problems", len(body.get("problems", [])), "nextBoot is scene.json",
                 Path(body.get("nextBoot") or "").resolve() == (self.d / "scene.json").resolve())
        self.cmd("value", 2)
        self.say("value", self.last("value", count=2))
        self.say("sleeper", self.last("sleeper", timeout=10), "then calls", self.last("after", timeout=10))

        # A breakpoint on the moved line stops there in the new code
        line = self.line_of("value")
        bps = dap.request("setBreakpoints", {"source": {"path": str(self.case), "name": "case.dm"},
                                             "breakpoints": [{"line": line}]})["breakpoints"]
        self.say("breakpoint verified", all(b.get("verified") for b in bps), "on its line", bps[0].get("line") == line)
        self.cmd("value", 0)
        stop = dap.event("stopped", 20)["body"]
        frame = dap.request("stackTrace", {"threadId": stop["threadId"]})["stackFrames"][0]
        self.say("stopped at the new line", frame.get("line") == line, "in", frame["name"].split(" ")[0].rsplit("/", 1)[-1])
        dap.request("setBreakpoints", {"source": {"path": str(self.case), "name": "case.dm"}, "breakpoints": []})
        dap.request("continue", {"threadId": stop["threadId"]})
        self.wait_log("cmd done\tvalue", count=3)

        # A var default: new objects get it
        self.edit("level", "\tvar/level = 3 // MARK:level")
        body = self.reload()
        self.say("default", "applied", body.get("applied"), "defaults", body.get("counts", {}).get("defaults"))
        self.cmd("level", 1)
        self.say("level", self.last("level"))

        # A world setting: held, nothing applied, it comes in with the reboot
        self.edit("fps", "\tfps = 20 // MARK:fps")
        self.edit("value", '\treturn "held" // MARK:value')
        body = self.reload()
        problems = body.get("problems", [])
        self.say("held", "applied", body.get("applied"), "needs", ",".join(sorted({p["needs"] for p in problems})),
                 "counts zero", all(v == 0 for v in body.get("counts", {}).values()),
                 "at the fps line", any(Path(p["file"]).name == "case.dm" and p["line"] == self.line_of("fps") for p in problems))
        self.cmd("value", 4)
        self.say("value", self.last("value", count=4))

        dap.relisten()
        dap.request("reboot")
        rebooting = dap.event("$opendream/rebooting", 30)["body"]
        self.say("rebooting event", "reason", rebooting.get("reason"))
        t0 = time.perf_counter()
        dap.reconnect(120)
        self.setup(False)
        self.note(f"reboot to ready: {(time.perf_counter() - t0) * 1000:.0f} ms")
        self.cmd("level", 2)
        self.cmd("value", 5)
        self.say("after reboot", "level", self.last("level", count=2), "value", self.last("value", count=5))

        # The client is back with hr.dmi from its disk cache: this server only hashed the file. Saved alone, bigger
        # and blue, it must reach the client and be drawn.
        self.say("client back", self.wait_log("login\t1", 120, count=2))
        self.probe.wait_ready()
        red_before, _ = self.pixels()
        write_icon(self.d / "hr.dmi", 64, (0, 0, 255, 255))
        body = self.reload()
        self.say("icon alone", "applied", body.get("applied"), "resources", body.get("counts", {}).get("resources"))
        red = blue = 0
        deadline = time.time() + 15
        while time.time() < deadline:
            red, blue = self.pixels()
            if blue > 0 and red == 0:
                break
            time.sleep(0.3)
        self.note(f"icon pixels: red before {red_before}, after red {red} blue {blue}")
        self.say("new icon drawn", red == 0 and blue > 0, "bigger", blue >= red_before * 3)

        dap.request("disconnect", {"terminateDebuggee": True})
        t0 = time.time()
        while odh.alive(self.server) and time.time() - t0 < 20:
            time.sleep(0.1)
        self.say("server exits on disconnect", not odh.alive(self.server))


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
            print("  " + line.split("\n")[0][:300])
    return r.out
