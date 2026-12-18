"""Quick performance and memory comparison of OpenDream and BYOND. See README.md.

    python -I perf.py micro [--budget S] [--repeat N] [--only a,b] [--engines byond,od] [--save NAME] [--baseline NAME]
    python -I perf.py tgmc [--game DIR] [--idle S] [--compile auto|yes|no] [--engines byond,od] [--dump]
                           [--save NAME] [--baseline NAME]
    python -I perf.py load [--engines od|byond,od] [--save NAME] [--baseline NAME] [--with NAME] [--trace PHASE]
"""
import json, os, re, shutil, statistics, subprocess, sys, threading, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE.parent / "parity"))
import fingerprint  # noqa: E402
import odh  # noqa: E402
import procmem  # noqa: E402
import procs  # noqa: E402

OUT = HERE.parent / "out" / "perf"
BUILD = OUT / "build"
SAMPLE_SECS = 0.05
ENGINES = ("byond", "od")
SERVER_KEY = {"od": "od_server", "byond": "by_server"}


def opt(a, name, default=None):
    return a[a.index(name) + 1] if name in a else default


class Sampler:
    """Samples private memory and CPU time of one process on a thread, so slow work in the caller does not
    leave gaps. mark() names the current step; each sample is kept with the step it was taken in."""

    def __init__(self, pid, interval=SAMPLE_SECS, before=None, server=False):
        # server: pid is a server as recorded (OD: the host); each sample reads its server child (new at a reboot)
        self.pid, self.interval, self.before, self.server = pid, interval, before, server
        self.samples = []  # (time, step, MB, cpu s)
        self.step = None
        self._stop = threading.Event()
        self._thread = threading.Thread(target=self._loop, daemon=True)
        self._thread.start()

    def _loop(self):
        while not self._stop.is_set():
            if self.before:
                self.before(self)
            pid = odh.server_pid(self.pid) if self.server else self.pid
            mb = procmem.private_mb(pid)
            if mb is not None:
                self.samples.append((time.time(), self.step, mb, procmem.cpu_seconds(pid) or 0.0))
            self._stop.wait(self.interval)

    def mark(self, step):
        self.step = step

    def stop(self):
        self._stop.set()
        self._thread.join()

    def mb(self, step):
        return [s[2] for s in self.samples if s[1] == step]

    @property
    def peak(self):
        return max((s[2] for s in self.samples), default=0.0)

    def last(self):
        return self.samples[-1] if self.samples else (time.time(), None, 0.0, 0.0)


def spawn_server(engine, cwd, dmb_or_json, log, params=""):
    if engine == "od":
        args = [str(odh.OD / "bin/Content.Server/OpenDreamServer.exe"), *odh.LOCAL_ONLY, "--cvar", f"net.port={procs.OD_PORT}",
                "--cvar", f"opendream.topic_port={procs.OD_TOPIC}", "--cvar", f"opendream.json_path={dmb_or_json}"]
        if params:
            args += ["--cvar", f"opendream.world_params={params}"]
        # Robust's own counters (network, ticks), read by load_net()
        args += ["--cvar", "metrics.enabled=true", "--cvar", f"metrics.port={odh.METRICS + 1}",
                 "--cvar", f"net.send_stats={SEND_STATS}"]
    else:
        args = [str(odh.BYOND / "dreamdaemon.exe"), str(dmb_or_json), str(procs.BY_PORT), "-trusted", "-invisible"]
        if params:
            args += ["-params", params]
    pid = odh.spawn(args, log, cwd)
    procs.started(pid)
    procs.remember(SERVER_KEY[engine], pid)
    return pid


def compile_od(d, dme):
    t0 = time.time()
    p = subprocess.Popen([str(odh.OD / "bin/DMCompiler/DMCompiler.exe"), "--suppress-unimplemented", dme], cwd=d,
                         stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
    s = Sampler(p.pid, 0.25)
    out = p.communicate()[0]
    s.stop()
    if p.returncode:
        raise SystemExit("OD compile failed:\n" + out[-3000:])
    return time.time() - t0, s.peak


def compile_byond(d, dme):
    t0 = time.time()
    p = subprocess.Popen([str(odh.BYOND / "dm.exe"), dme], cwd=d, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                         text=True, encoding="utf-8", errors="replace")
    s = Sampler(p.pid, 0.25)
    out = p.communicate()[0]
    s.stop()
    if not re.search(r"\b0 errors", out):
        raise SystemExit("BYOND compile failed:\n" + out[-3000:])
    return time.time() - t0, s.peak


def save(kind, label, data):
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / f"{kind}_{label}.json").write_text(json.dumps(data, indent=1))


def load_saved(kind, label):
    f = OUT / f"{kind}_{label}.json"
    if not f.exists():
        raise SystemExit(f"no saved {kind} results named {label} ({f})")
    return json.loads(f.read_text())


# --- micro -------------------------------------------------------------------------------------------------

def micro_build(a):
    d = BUILD / "micro"
    if d.exists():
        shutil.rmtree(d)
    shutil.copytree(HERE / "micro", d)
    shutil.copy(HERE.parent / "parity" / "fixtures" / "test.dmi", d / "test.dmi")
    cfg = f"budget={opt(a, '--budget', '0.3')}&settle={opt(a, '--settle', '5')}&repeat={opt(a, '--repeat', '1')}"
    if "--only" in a:
        cfg += "&only=" + opt(a, "--only")
    (d / "perf_config.txt").write_text(cfg)
    compile_byond(d, "scene.dme")
    compile_od(d, "scene.dme")
    return d


class Progress:
    """Reads the world's progress file on the sampler thread, so each sample has the step it was taken in."""

    def __init__(self, path):
        self.path, self.pos, self.lines = path, 0, []
        self.changed = time.time()

    def __call__(self, sampler):
        try:
            with open(self.path, "rb") as f:
                f.seek(self.pos)
                data = f.read()
        except OSError:
            return
        # Only whole lines; the world may be part way through a write
        data = data[:data.rfind(b"\n") + 1]
        if not data:
            return
        self.pos += len(data)
        self.changed = time.time()
        for line in data.decode("utf-8", "replace").splitlines():
            if not line:
                continue
            f = line.split("\t")
            self.lines.append((time.time(), sampler.last()[2], f))
            if f[0] in ("B", "M", "A", "H"):
                sampler.mark((f[0], f[1]))
            elif f[0] in ("T", "R"):
                sampler.mark(None)


def micro_run(engine, d):
    prog = d / f"progress_{engine}.txt"
    if prog.exists():
        prog.unlink()
    t0 = time.time()
    pid = spawn_server(engine, d, d / ("scene.json" if engine == "od" else "scene.dmb"), OUT / f"micro_{engine}.log")
    progress = Progress(prog)
    s = Sampler(pid, before=progress, server=True)
    res = {"time": {}, "mem": {}}
    try:
        while not any(f[0] == "#DONE" for _, _, f in progress.lines):
            if time.time() - progress.changed > 60 or procmem.private_mb(pid) is None:
                last = progress.lines[-1][2] if progress.lines else ["nothing"]
                print(f"  {engine}: stopped after {last} (see {OUT / f'micro_{engine}.log'})")
                break
            time.sleep(0.1)
    finally:
        s.stop()
        _, _, _, cpu = s.last()
        procs.stop()
    gc_kib = {}
    for when, mb_now, f in progress.lines:
        if f[0] == "#START":
            res["start_s"], res["start_mb"] = when - t0, mb_now
        elif f[0] == "T":
            mb = s.mb(("B", f[1]))
            us = 1000 * float(f[3]) / max(float(f[2]), 1)
            # --repeat: the fastest pass
            if f[1] in res["time"] and res["time"][f[1]]["us"] <= us:
                continue
            res["time"][f[1]] = {"iters": int(float(f[2])), "ms": float(f[3]), "ds": float(f[4]), "us": us,
                                 "peak_mb": max(mb, default=0.0), "grow_mb": (mb[-1] - mb[0]) if mb else 0.0,
                                 "alloc_b": float(f[5]) if len(f) > 5 else None}
        elif f[0] == "G":
            gc_kib[(f[1], f[2])] = float(f[3])
        elif f[0] == "H":
            if (f[1], "base") in gc_kib and (f[1], "held") in gc_kib:
                # OD: exact managed heap after a full collection. Private bytes keeps freed heap, so it is noisy.
                mb = (gc_kib[(f[1], "held")] - gc_kib[(f[1], "base")]) / 1024
            else:
                base, held = s.mb(("M", f[1])), s.mb(("H", f[1]))
                if not (base and held):
                    continue
                mb = statistics.median(held) - statistics.median(base)
            res["mem"][f[1]] = {"count": int(f[2]), "mb": mb}
    res.update(wall_s=time.time() - t0, cpu_s=cpu, peak_mb=s.peak)
    # Net bytes per item: the list slot cost from "_slots" comes off every other case
    slots = res["mem"].pop("_slots", None)
    per_slot = slots["mb"] / slots["count"] if slots else 0.0
    for m in res["mem"].values():
        m["bytes"] = (m["mb"] - per_slot * m["count"]) * 2**20 / m["count"]
    return res


def ratio(a, b):
    return a / b if b else float("nan")


def micro_report(res, base=None):
    by, od = res.get("byond", {}), res.get("od", {})
    lines = []
    for e, r in res.items():
        lines.append(f"{e:5}: world start {r.get('start_s', 0):5.1f}s at {r.get('start_mb', 0):6.0f} MB, "
                     f"whole run {r['wall_s']:5.1f}s wall, {r['cpu_s']:5.1f}s CPU, peak {r['peak_mb']:6.0f} MB")
    bcol = "  OD vs base" if base else ""
    lines += ["", f"{'case':28} {'BYOND us':>10} {'OD us':>10} {'OD/BYOND':>9} {'BYOND MB':>9} {'OD MB':>8} {'OD grow':>8}{'OD B/run':>9}{bcol}"]
    names = list(dict.fromkeys(list(by.get("time", {})) + list(od.get("time", {}))))
    for n in names:
        b, o = by.get("time", {}).get(n), od.get("time", {}).get(n)
        r = ratio(o["us"], b["us"]) if b and o else float("nan")
        row = (f"{n:28} {b['us'] if b else float('nan'):10.3f} {o['us'] if o else float('nan'):10.3f} {r:9.2f} "
               f"{b['peak_mb'] if b else 0:9.0f} {o['peak_mb'] if o else 0:8.0f} {o['grow_mb'] if o else 0:+8.0f}"
               f"{o['alloc_b'] if o and o.get('alloc_b') is not None else float('nan'):9.0f}")
        if base and o and n in base.get("od", {}).get("time", {}):
            br = ratio(o["us"], base["od"]["time"][n]["us"])
            row += f"  {br:9.2f}" + ("  <-- slower" if br > 1.5 else "  faster" if br < 0.67 else "")
        if r > 3:
            row += "  <-- OD slow"
        lines.append(row)
    lines += ["", f"{'held objects':28} {'BYOND B/each':>12} {'OD B/each':>10} {'OD/BYOND':>9}{bcol}"]
    names = list(dict.fromkeys(list(by.get("mem", {})) + list(od.get("mem", {}))))
    for n in names:
        b, o = by.get("mem", {}).get(n), od.get("mem", {}).get(n)
        row = (f"{n:28} {b['bytes'] if b else float('nan'):12.0f} {o['bytes'] if o else float('nan'):10.0f} "
               f"{ratio(o['bytes'], b['bytes']) if b and o else float('nan'):9.2f}")
        if base and o and n in base.get("od", {}).get("mem", {}):
            row += f"  {ratio(o['bytes'], base['od']['mem'][n]['bytes']):9.2f}"
        lines.append(row)
    return "\n".join(lines)


def cmd_micro(a):
    engines = opt(a, "--engines", ",".join(ENGINES)).split(",")
    base = load_saved("micro", opt(a, "--baseline")) if "--baseline" in a else None
    procs.stop()
    t0 = time.time()
    d = micro_build(a)
    print(f"built in {time.time() - t0:.0f}s", flush=True)
    res = {}
    for e in engines:
        res[e] = micro_run(e, d)
        print(f"{e}: {len(res[e]['time'])} timed, {len(res[e]['mem'])} memory cases in {res[e]['wall_s']:.0f}s", flush=True)
    save("micro", opt(a, "--save", "latest"), res)
    text = micro_report(res, base)
    (OUT / "micro.txt").write_text(text, encoding="utf-8")
    print("\n" + text + f"\n\nsaved {OUT / 'micro.txt'}")


def cmd_profile(a):
    """profile <case> [--secs N] [--top N]: runs one micro case on OD for longer and samples the server with
    dotnet-trace while it runs, then ranks self and inclusive time on the game thread."""
    case, secs, top = a[0], int(opt(a, "--secs", "5")), opt(a, "--top", "35")
    procs.stop()
    d = micro_build(["--only", case, "--budget", str(secs + 4)])
    prog = d / "progress_od.txt"
    if prog.exists():
        prog.unlink()
    pid = spawn_server("od", d, d / "scene.json", OUT / "profile_od.log")
    try:
        t0 = time.time()
        while not (prog.exists() and "\nB\t" in "\n" + prog.read_text(encoding="utf-8", errors="replace")):
            if time.time() - t0 > 60:
                raise SystemExit(f"case '{case}' never started (see {OUT / 'profile_od.log'})")
            time.sleep(0.1)
        time.sleep(1)  # past the first tick and the JIT
        out = OUT / f"profile_{re.sub(r'[^a-z0-9]+', '_', case.lower())}.nettrace"
        subprocess.run(["dotnet-trace", "collect", "-p", str(odh.server_pid(pid)), "--profile", opt(a, "--mode", "dotnet-sampled-thread-time"),
                        "--duration", f"00:00:00:{secs:02d}", "--format", "speedscope", "-o", str(out)],
                       check=True, capture_output=True)
    finally:
        procs.stop()
    subprocess.run([sys.executable, "-I", str(HERE.parent / "speedscope.py"), str(out.with_suffix(".speedscope.json")),
                    "auto", top])


# --- tgmc --------------------------------------------------------------------------------------------------

SOURCE_DIRS = ("code", "interface", "modular_RUtils", "_maps", "maps")
INIT_RX = re.compile(r"Initializations complete within ([\d.]+) second")


def newest_source(game, dme):
    newest = (game / dme).stat().st_mtime
    for sub in SOURCE_DIRS:
        for root, _, files in os.walk(game / sub):
            for f in files:
                if f.endswith((".dm", ".dme", ".dmm", ".dmf")):
                    newest = max(newest, os.stat(os.path.join(root, f)).st_mtime)
    return newest


def tgmc_compile(game, dme, engines, mode):
    out = {}
    src = newest_source(game, dme) if mode == "auto" else 0
    stem = dme[:-4]
    for e in engines:
        target = game / (f"{stem}.json" if e == "od" else f"{stem}.dmb")
        record = None
        if e == "od":  # by content: fingerprint.py
            fresh, _, record = fingerprint.check(target, game / dme, odh.od_compile_args([], dme))
        else:
            fresh = target.exists() and target.stat().st_mtime > src
        if mode == "no" or (mode == "auto" and fresh):
            continue
        print(f"{e}: compiling {dme}", flush=True)
        secs, peak = (compile_od if e == "od" else compile_byond)(game, dme)
        if record:
            record()
        out[e] = {"compile_s": secs, "compile_peak_mb": peak}
        print(f"{e}: compiled in {secs:.0f}s, compiler peak {peak:.0f} MB", flush=True)
    return out


def tgmc_run(engine, game, dme, idle, dump, trace=0):
    logdir = game / "data" / "logs" / f"odperf_{engine}"
    if logdir.exists():
        shutil.rmtree(logdir, ignore_errors=True)
    stem = dme[:-4]
    log = OUT / f"tgmc_{engine}.log"
    t0 = time.time()
    pid = spawn_server(engine, game, game / (f"{stem}.json" if engine == "od" else f"{stem}.dmb"), log,
                       f"log-directory=odperf_{engine}")
    s = Sampler(pid, 0.25, server=True)
    s.mark("init")
    res = {}
    try:
        while True:
            text = ""
            for f in (log, logdir / "runtime.log"):
                try:
                    text += f.read_text(encoding="utf-8", errors="replace")
                except OSError:
                    pass
            m = INIT_RX.search(text)
            if m:
                _, _, mb, cpu = s.last()
                res.update(boot_s=time.time() - t0, init_reported_s=float(m.group(1)), init_mb=mb,
                           init_peak_mb=s.peak, init_cpu_s=cpu)
                break
            if not odh.alive(pid) or time.time() - t0 > 900:
                raise SystemExit(f"{engine}: no 'Initializations complete' (see {log} and {logdir})")
            time.sleep(0.5)
        print(f"{engine}: initialized in {res['boot_s']:.0f}s at {res['init_mb']:.0f} MB; idling {idle}s", flush=True)
        s.mark("idle")
        _, _, _, cpu0 = s.last()
        if trace and engine == "od":
            res["trace"] = str(trace_server(pid, trace, "tgmc_idle"))
            time.sleep(max(0.0, idle - trace))
        else:
            time.sleep(idle)
        _, _, mb, cpu1 = s.last()
        idle_mb = s.mb("idle")
        res.update(idle_cpu_pct=100 * (cpu1 - cpu0) / idle, idle_end_mb=mb,
                   idle_peak_mb=max(idle_mb, default=mb), peak_mb=s.peak)
        if dump and engine == "od":
            res["heap_report"] = str(heap_audit(pid))
    finally:
        s.stop()
        procs.stop()
    return res


def trace_server(pid, secs, name):
    """Samples the OD server's threads for secs (dotnet-trace) and writes a speedscope file and a summary."""
    out = OUT / f"{name}.nettrace"
    subprocess.run(["dotnet-trace", "collect", "-p", str(odh.server_pid(pid)), "--profile", "dotnet-sampled-thread-time",
                    "--duration", f"00:00:00:{secs:02d}", "--format", "speedscope", "-o", str(out)],
                   check=True, capture_output=True)
    ss = out.with_suffix(".speedscope.json")
    r = subprocess.run([sys.executable, "-I", str(HERE.parent / "speedscope.py"), str(ss), "auto", "50"],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    summary = OUT / f"{name}_profile.txt"
    summary.write_text(r.stdout, encoding="utf-8")
    return summary


def threads_server(pid, secs, name):
    """Exact CPU of each OD server thread for secs (OS thread times, with names): out/perf/<name>_threads.txt"""
    r = subprocess.run(["pwsh", "-NoProfile", "-File", str(HERE.parent / "threads.ps1"), "-ProcessId", str(odh.server_pid(pid)),
                        "-Seconds", str(secs), "-Top", "25"], capture_output=True, text=True)
    (OUT / f"{name}_threads.txt").write_text(r.stdout + r.stderr, encoding="utf-8")


def heap_audit(pid):
    """Dumps the OpenDream server and attributes the managed heap to DM types and vars (DMHeapAudit)."""
    dmp, report = OUT / "tgmc_od.dmp", OUT / "tgmc_od_heap.txt"
    if dmp.exists():
        dmp.unlink()
    print("od: writing a process dump for DMHeapAudit", flush=True)
    subprocess.run(["dotnet-dump", "collect", "-p", str(odh.server_pid(pid)), "-o", str(dmp)], check=True, capture_output=True)
    procs.stop()
    print("od: running DMHeapAudit (about a minute)", flush=True)
    subprocess.run([str(odh.OD / "bin/DMHeapAudit/DMHeapAudit.exe"), str(dmp), str(report)], check=True)
    # DMHeapAudit charges only DM objects. The CLR type totals show the engine side too.
    clr_stats(dmp, OUT / "tgmc_od_clr.txt")
    dmp.unlink()
    return report


def clr_stats(dmp, out, top=60):
    """Writes the largest CLR types in a dump (SOS dumpheap -stat) to out and returns the lines."""
    r = subprocess.run(["dotnet-dump", "analyze", str(dmp), "-c", "dumpheap -stat -live", "-c", "exit"],
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    rows = []
    for line in r.stdout.splitlines():
        m = re.match(r"\s*[0-9a-f]+\s+([\d,]+)\s+([\d,]+)\s+(.+)$", line)
        if m:
            rows.append((int(m.group(2).replace(",", "")), int(m.group(1).replace(",", "")), m.group(3).strip()))
    rows.sort(reverse=True)
    total = sum(r[0] for r in rows)
    lines = [f"CLR heap {total / 2**20:,.0f} MiB in {sum(r[1] for r in rows):,} objects", "",
             f"{'MiB':>9} {'count':>11} {'B each':>8}  type"]
    lines += [f"{b / 2**20:9.1f} {n:11,} {b // max(n, 1):8}  {t}" for b, n, t in rows[:top]]
    out.write_text("\n".join(lines), encoding="utf-8")
    return lines


def cmd_heap(a):
    """heap <dir> [--wait TEXT] [--top N]: compiles a small DM project in dir with OD, boots it, waits for
    TEXT in world.log (default HELD READY), dumps the server and prints the largest CLR types."""
    d = Path(a[0]).resolve()
    dme = next(d.glob("*.dme")).name
    wait, top = opt(a, "--wait", "HELD READY"), int(opt(a, "--top", "40"))
    procs.stop()
    compile_od(d, dme)
    log = OUT / "heap_od.log"
    pid = spawn_server("od", d, d / (dme[:-4] + ".json"), log)
    try:
        line, secs = odh.wait_log(log, re.escape(wait), 300, pid)
        print(f"ready in {secs:.0f}s at {procmem.private_mb(odh.server_pid(pid)):.0f} MB private", flush=True)
        dmp = OUT / "heap_od.dmp"
        if dmp.exists():
            dmp.unlink()
        subprocess.run(["dotnet-dump", "collect", "-p", str(odh.server_pid(pid)), "-o", str(dmp)], check=True, capture_output=True)
    finally:
        procs.stop()
    lines = clr_stats(dmp, OUT / "heap_od_clr.txt", top)
    dmp.unlink()
    print("\n".join(lines) + f"\n\nsaved {OUT / 'heap_od_clr.txt'}")


def tgmc_report(res, base=None):
    rows = [("compile s", "compile_s", "{:.0f}"), ("compiler peak MB", "compile_peak_mb", "{:.0f}"),
            ("boot to init s", "boot_s", "{:.0f}"), ("init (game's own figure) s", "init_reported_s", "{:.1f}"),
            ("MB at init", "init_mb", "{:.0f}"), ("peak MB during init", "init_peak_mb", "{:.0f}"),
            ("CPU s to init", "init_cpu_s", "{:.0f}"), ("idle CPU % of a core", "idle_cpu_pct", "{:.1f}"),
            ("MB after idle", "idle_end_mb", "{:.0f}"), ("peak MB", "peak_mb", "{:.0f}")]
    bcol = f" {'OD base':>9}" if base else ""
    lines = [f"{'':28} {'BYOND':>9} {'OD':>9} {'OD/BYOND':>9}{bcol}"]
    for label, key, fmt in rows:
        b, o = res.get("byond", {}).get(key), res.get("od", {}).get(key)
        if b is None and o is None:
            continue
        cell = lambda v: (fmt.format(v) if v is not None else "-").rjust(9)
        row = f"{label:28} {cell(b)} {cell(o)} {ratio(o, b) if b and o else float('nan'):9.2f}"
        if base:
            row += f" {cell(base.get('od', {}).get(key))}"
        lines.append(row)
    if "heap_report" in res.get("od", {}):
        lines.append(f"\nOD heap by DM type: {res['od']['heap_report']}")
    return "\n".join(lines)


def cmd_tgmc(a):
    game = Path(opt(a, "--game", r"E:\GithubRepos\TerraGov-Marine-Corps")).resolve()
    dme = opt(a, "--dme", "tgmc.dme")
    engines = opt(a, "--engines", ",".join(ENGINES)).split(",")
    idle = float(opt(a, "--idle", "20"))
    base = load_saved("tgmc", opt(a, "--baseline")) if "--baseline" in a else None
    procs.stop()
    res = {e: {} for e in engines}
    for e, r in tgmc_compile(game, dme, engines, opt(a, "--compile", "auto")).items():
        res[e].update(r)
    for e in engines:
        res[e].update(tgmc_run(e, game, dme, idle, "--dump" in a, int(opt(a, "--trace", "0"))))
    save("tgmc", opt(a, "--save", "latest"), res)
    text = tgmc_report(res, base)
    (OUT / "tgmc.txt").write_text(text, encoding="utf-8")
    print("\n" + text + f"\n\nsaved {OUT / 'tgmc.txt'}")


# --- load --------------------------------------------------------------------------------------------------

LOAD_GAME = r"E:\GithubRepos\TerraGov-Marine-Corps-odtour"
LOAD_SHIP = "multiz_debug"


def load_world(game):
    """odtourload.dme in the TGMC worktree of the tour: tgmc.dme, the lone round start and the load director.
    (Names start with "odtour": that worktree's git excludes them.)"""
    text = (game / "tgmc.dme").read_text("utf-8", "replace") + "\n"
    for src, name in ((HERE.parent / "tour" / "roundstart.dm", "odtour_roundstart.dm"), (HERE / "load.dm", "odtour_load.dm")):
        shutil.copy(src, game / name)
        text += f'#include "{name}"\n'
    dme = game / "odtourload.dme"
    if not dme.exists() or dme.read_text("utf-8", "replace") != text:
        dme.write_text(text, "utf-8")
    (game / "data" / "next_ship.json").write_text((game / "_maps" / f"{LOAD_SHIP}.json").read_text("utf-8"), "utf-8")
    return "odtourload.dme"


def load_compile(engine, game, dme):
    """Compiles when an input changed (OD: fingerprint.py, by content; BYOND: a source file newer than the build).
    CBT as TGMC's own build."""
    target = game / (dme[:-4] + (".json" if engine == "od" else ".dmb"))
    record = None
    if engine == "od":
        fresh, _, record = fingerprint.check(target, game / dme, odh.od_compile_args(["CBT"], dme))
    else:
        newest = max(newest_source(game, dme), (game / "odtour_load.dm").stat().st_mtime)
        fresh = target.exists() and target.stat().st_mtime > newest
    if fresh:
        return 0.0
    t0 = time.time()
    if engine == "od":
        cmd = [str(odh.OD / "bin/DMCompiler/DMCompiler.exe"), *odh.od_compile_args(["CBT"], dme)]
    else:
        cmd = [str(odh.BYOND / "dm.exe"), "-DCBT", dme]
    r = subprocess.run(cmd, cwd=game, capture_output=True, text=True, encoding="utf-8", errors="replace")
    bad = r.returncode if engine == "od" else not re.search(r"\b0 errors", r.stdout)
    if bad:
        raise SystemExit(f"{engine} compile failed:\n" + (r.stdout + r.stderr)[-3000:])
    if record:
        record()
    return time.time() - t0


def load_client(engine, game, count=1):
    """Connects the watching clients. More than one only on OD (each with its own name); the extra ones are kept
    under their own state keys and stopped by load_run."""
    extra = []
    for i in range(count if engine == "od" else 1):
        if engine == "od":
            args = [str(odh.OD / "bin/Content.Client/OpenDreamClient.exe"), "--connect", "--connect-address",
                    f"udp://127.0.0.1:{procs.OD_PORT}", "--username", f"load{i + 1}", *odh.NO_FILE_LOG]
        else:
            args = [str(odh.BYOND / "dreamseeker.exe"), f"byond://127.0.0.1:{procs.BY_PORT}"]
        pid = odh.spawn(args, OUT / f"load_{engine}_client{i + 1}.log", game)
        if i == 0:
            procs.remember("od_client" if engine == "od" else "by_client", pid)
        else:
            extra.append(pid)
    return extra


SEND_STATS = OUT / "load_send_stats.tsv"


def load_kinds():
    """{kind: (messages, bytes)} sent by the OD server so far (cvar net.send_stats; written each second)"""
    try:
        rows = [ln.split("\t") for ln in SEND_STATS.read_text("utf-8").splitlines()]
    except OSError:
        return {}
    return {r[0]: (int(r[1]), int(r[2])) for r in rows if len(r) == 3}


def load_net():
    """{sent_packets, sent_bytes, sent_messages} of the OD server so far (Robust metrics), or {} when not there"""
    import urllib.request
    try:
        text = urllib.request.urlopen(f"http://localhost:{odh.METRICS + 1}/metrics", timeout=2).read().decode()
    except OSError:
        return {}
    return {m.group(1): float(m.group(2)) for m in re.finditer(r"^robust_net_(sent_\w+) ([\d.e+]+)$", text, re.M)}


def alloc_server(pid, secs, name):
    """Captures the OD server's allocations for secs (dotnet-trace gc-verbose: one sample for each ~100 KB
    allocated, with its type and stack). Rank it with: dotnet run --project alloctop -- <file> [topN] [frames]"""
    out = OUT / f"{name}.nettrace"
    subprocess.run(["dotnet-trace", "collect", "-p", str(odh.server_pid(pid)), "--profile", "gc-verbose",
                    "--duration", f"00:00:00:{secs:02d}", "-o", str(out)], check=True, capture_output=True)
    return out


def load_run(engine, game, dme, trace_phases=(), clients=1, alloc_phases=(), thread_phases=()):
    """Runs the director to DONE. Each phase: the director's own numbers, and CPU seconds and memory of the
    server process between its begin and end lines."""
    plog = game / f"load_{engine}.log"
    plog.unlink(missing_ok=True)
    log = OUT / f"load_{engine}.log"
    t0 = time.time()
    pid = spawn_server(engine, game, game / (dme[:-4] + (".json" if engine == "od" else ".dmb")), log,
                       f"log-directory=odload_{engine}")
    phases, notes, seen, open_phase, extra_clients = {}, [], 0, None, []
    try:
        while True:
            lines = plog.read_text("utf-8", "replace").splitlines() if plog.exists() else []
            for line in lines[seen:]:
                spid = odh.server_pid(pid)  # the host's server child
                now, cpu, mb = time.time(), procmem.cpu_seconds(spid) or 0.0, procmem.private_mb(spid) or 0.0
                parts = line.split(" ")
                if parts[0] == "WAITCLIENT":
                    extra_clients = load_client(engine, game, clients)
                elif parts[0] == "NOTE":
                    notes.append(line[5:])
                elif parts[0] == "PHASE" and parts[2] == "begin":
                    if "boot_s" not in phases:
                        phases["boot_s"] = now - t0
                    open_phase = (parts[1], now, cpu, load_net() if engine == "od" and clients else {},
                                  load_kinds() if engine == "od" and clients else {})
                    if parts[1] in alloc_phases and engine == "od":
                        threading.Thread(target=alloc_server, args=(pid, 10, f"alloc_{parts[1]}"), daemon=True).start()
                    if parts[1] in thread_phases and engine == "od":
                        threading.Thread(target=threads_server, args=(pid, 8, f"load_{parts[1]}"), daemon=True).start()
                    if parts[1] in trace_phases and engine == "od":
                        threading.Thread(target=trace_server, args=(pid, 10, f"load_{parts[1]}"), daemon=True).start()
                elif parts[0] == "PHASE" and parts[2] == "end" and open_phase:
                    d = {k: float(v) for k, v in (kv.split("=") for kv in parts[3:] if "=" in kv)}
                    d["clients"] = clients
                    d.update(wall_s=now - open_phase[1], proc_cpu_s=cpu - open_phase[2], mb=mb)
                    net = load_net() if open_phase[3] else {}
                    d.update({f"net_{k}": net[k] - v for k, v in open_phase[3].items() if k in net})
                    if open_phase[4]:
                        time.sleep(1.1)  # the server writes the file once a second
                        kinds = load_kinds()
                        d["kinds"] = {k: [c - open_phase[4].get(k, (0, 0))[0], b - open_phase[4].get(k, (0, 0))[1]]
                                      for k, (c, b) in kinds.items() if c > open_phase[4].get(k, (0, 0))[0]}
                    phases[parts[1]] = d
                    open_phase = None
            seen = len(lines)
            if "DONE" in lines:
                break
            if not odh.alive(pid):
                raise SystemExit(f"{engine}: the server ended (see {log})")
            if time.time() - t0 > 600:
                raise SystemExit(f"{engine}: no DONE after 600 s; phases so far {list(phases)} (see {log}, {plog})")
            time.sleep(0.05)
    finally:
        procs.stop()
        for p in extra_clients:  # PIDs this run started
            if odh.alive(p):
                odh.kill(p)
    return {"phases": phases, "notes": notes, "total_s": time.time() - t0}


def load_report(res, base=None):
    """Timed phases (a fixed length of game time): "load" is CPU seconds of the server process for each second of
    game time (1.0 is one core busy all the time) and "slow" is real time / game time (1.00 keeps up). One-shot
    work (no game time passes, e.g. spawning): CPU seconds and real seconds for the whole job."""
    engines = [e for e in ENGINES if e in res]
    lines = []
    for e in engines:
        r = res[e]
        lines.append(f"{e}: boot to first phase {r['phases'].get('boot_s', 0):.0f} s, whole run {r['total_s']:.0f} s"
                     + (f", compile {r['compile_s']:.0f} s" if r.get("compile_s") else ""))
        lines += [f"  note: {n}" for n in r["notes"]]
    names = [n for n in res[engines[-1]]["phases"] if n != "boot_s"]

    def phase(e, n, src=res):
        return src.get(e, {}).get("phases", {}).get(n)

    def timed(d):
        return d.get("game_s", 0) >= 0.05

    def value(d):  # the number to compare: load for a timed phase, CPU seconds for one-shot work
        return d["proc_cpu_s"] / d["game_s"] if timed(d) else d["proc_cpu_s"]

    def ratios(n):
        out = ""
        od, by = phase("od", n), phase("byond", n)
        if len(engines) == 2:
            out += f" | {value(od) / value(by):11.1f}x" if od and by and value(by) > 0 else " | " + " " * 12
        if base:
            old = phase("od", n, base)
            out += f" | {value(od) / value(old):9.2f}x" if od and old and value(old) > 0 else ""
        return out

    tail = (" | OD/BYOND cpu" if len(engines) == 2 else "") + (" | OD vs base" if base else "")
    head = f"{'timed phase':15}" + "".join(f" | {e + ' load':>10} {'slow':>5} {'cpu%max':>7} {'MB':>6}" for e in engines) + tail
    lines += ["", head, "-" * len(head)]
    for n in names:
        if not any(phase(e, n) and timed(phase(e, n)) for e in engines):
            continue
        row = f"{n:15}"
        for e in engines:
            d = phase(e, n)
            row += (f" | {value(d):10.3f} {d['real_s'] / d['game_s']:5.2f} {d.get('cpu_max', 0):7.0f} {d['mb']:6.0f}"
                    if d and timed(d) else " | " + " " * 31)
        lines.append(row + ratios(n))
    head = f"{'one-shot work':15}" + "".join(f" | {e + ' cpu s':>10} {'real s':>7}" for e in engines) + tail
    lines += ["", head, "-" * len(head)]
    for n in names:
        if any(phase(e, n) and timed(phase(e, n)) for e in engines):
            continue
        row = f"{n:15}"
        for e in engines:
            d = phase(e, n)
            row += f" | {d['proc_cpu_s']:10.2f} {d['wall_s']:7.2f}" if d else " | " + " " * 18
        lines.append(row + ratios(n))
    lines.append("")
    for n in names:  # what the OD server sent to all clients together, for each second of the phase
        d = phase("od", n) or {}
        if d.get("net_sent_packets") and d.get("wall_s"):
            w = d["wall_s"]
            lines.append(f"  net {n:14} {d['net_sent_packets'] / w:8.0f} packets/s {d['net_sent_bytes'] / w / 1024:8.0f} KiB/s"
                         f" {d.get('net_sent_messages', 0) / w:8.0f} messages/s"
                         f" {d['net_sent_bytes'] / max(d['net_sent_packets'], 1):6.0f} B/packet")
    for n in ("xeno_fight", "gunfire"):  # by kind of message: for each client, each second (before compression)
        d = phase("od", n) or {}
        if d.get("kinds"):
            per = d["wall_s"] * max(d.get("clients", 1), 1)
            total = sum(b for _, b in d["kinds"].values())
            lines.append(f"  sent in {n}, a client a second ({total / per / 1024:.0f} KiB/s):")
            for kind, (count, size) in sorted(d["kinds"].items(), key=lambda kv: -kv[1][1])[:9]:
                lines.append(f"    {size / per / 1024:7.1f} KiB/s {100 * size / total:5.1f}% {count / per:7.0f} msg/s"
                             f" {size / max(count, 1):7.0f} B each  {kind}")
    for n in names:  # OD garbage collection over the phase (load.dm, __od_gc_stats)
        d = phase("od", n) or {}
        if "alloc_mb" in d and d.get("wall_s"):
            lines.append(f"  gc {n:15} {d['alloc_mb']:8.0f} MiB allocated ({d['alloc_mb'] / d['wall_s']:6.0f} MiB/s)"
                         f" gen0/1/2 {d['gc0']:.0f}/{d['gc1']:.0f}/{d['gc2']:.0f}"
                         f" paused {d['gc_pause_ms']:.0f} ms ({100 * d['gc_pause_ms'] / 1000 / d['wall_s']:.1f}% of real time)")
    extras = ("count", "xeno_moves_seen", "xenos_alive", "shots")
    for n in names:
        for e in engines:
            d = phase(e, n) or {}
            got = [f"{k}={d[k]:.0f}" for k in extras if k in d]
            if got:
                lines.append(f"  {n} ({e}): " + " ".join(got))
    return "\n".join(lines)


def load_procs_report(phases, top=40):
    """Proc self ms of each phase, OD beside BYOND (out/perf/load_procs_<engine>_<phase>.tsv), most OD time first.
    Names lose "/proc" and "/verb" (BYOND leaves them out)."""
    def read(engine, phase):
        f = OUT / f"load_procs_{engine}_{phase}.tsv"
        rows = {}
        if f.exists():
            for line in f.read_text("utf-8", "replace").splitlines():
                f2 = line.split("\t")  # name, self ms, and on OD resumes
                name, ms = f2[0], (f2[1] if len(f2) > 1 else "")
                if name and ms:
                    name = name.replace("/proc/", "/").replace("/verb/", "/")
                    rows[name] = rows.get(name, 0.0) + float(ms or 0)
        return rows

    out = []
    for phase in phases:
        od, by = read("od", phase), read("byond", phase)
        if not od and not by:
            continue
        out.append(f"\nproc self ms in {phase}: OD {sum(od.values()):.0f}, BYOND {sum(by.values()):.0f}"
                   f" (OD procs {len(od)}, BYOND procs {len(by)})")
        out.append(f"  {'OD ms':>8} {'BYOND ms':>9} {'OD/BY':>6} {'OD-BY':>7}  proc")
        for name in sorted(set(od) | set(by), key=lambda n: -(od.get(n, 0) - by.get(n, 0)))[:top]:
            o, b = od.get(name, 0.0), by.get(name, 0.0)
            ratio = f"{o / b:6.1f}" if b > 0 else "     -"
            out.append(f"  {o:8.1f} {b:9.1f} {ratio} {o - b:7.1f}  {name}")
    return "\n".join(out)


def cmd_load(a):
    """load [--client] [--engines od|byond,od] [--save NAME] [--baseline NAME] [--with NAME] [--trace PHASE]:
    --client connects one client that watches the place as an observer (the server then sends it the fight);
    --clients N connects N (OD only). --trace a,b samples the OD server for 10 s from the start of each phase;
    --alloc a,b captures its allocations the same way (out/perf/alloc_<phase>.nettrace, read with alloctop).
    --threads a,b writes the exact CPU of each server thread over 8 s of each phase (out/perf/load_<phase>_threads.txt).
    --procs a,b: DM proc self time over each phase (BYOND world.Profile, OD __od_proc_profile), out/perf/
    load_procs_<engine>_<phase>.tsv and a side by side table. Profiling slows both engines: do not --save such a run.
    --with NAME shows a saved run of the other engine beside this one (BYOND is run once, then kept)."""
    game = Path(opt(a, "--game", LOAD_GAME)).resolve()
    engines = opt(a, "--engines", "od").split(",")
    base = load_saved("load", opt(a, "--baseline")) if "--baseline" in a else None
    procs.stop()
    dme = load_world(game)
    flag = game / "odtour_load_client.txt"
    clients = int(opt(a, "--clients", "1" if "--client" in a else "0"))
    flag.write_text(str(clients), "utf-8") if clients else flag.unlink(missing_ok=True)
    procs_flag, proc_phases = game / "odtour_load_procs.txt", opt(a, "--procs", "")
    procs_flag.write_text(f",{proc_phases},", "utf-8") if proc_phases else procs_flag.unlink(missing_ok=True)
    res = {}
    for e in engines:
        secs = load_compile(e, game, dme)
        if secs:
            print(f"{e}: compiled in {secs:.0f} s", flush=True)
        for old in game.glob(f"load_procs_{e}_*.tsv"):
            old.unlink()
        res[e] = load_run(e, game, dme, opt(a, "--trace", "").split(","), clients, opt(a, "--alloc", "").split(","),
                          opt(a, "--threads", "").split(","))
        res[e]["compile_s"] = secs
        for got in game.glob(f"load_procs_{e}_*.tsv"):
            shutil.copy(got, OUT / got.name)
        print(f"{e}: run took {res[e]['total_s']:.0f} s", flush=True)
    procs_flag.unlink(missing_ok=True)
    if proc_phases:
        print(load_procs_report(proc_phases.split(",")))
    save("load", opt(a, "--save", f"latest_clients{clients}" if clients else "latest"), res)
    shown = dict(res)
    if "--with" in a:
        for e, r in load_saved("load", opt(a, "--with")).items():
            shown.setdefault(e, r)
    text = load_report(shown, base)
    (OUT / "load.txt").write_text(text, encoding="utf-8")
    print("\n" + text + f"\n\nsaved {OUT / 'load.txt'}")


def main(a):
    cmds = {"micro": cmd_micro, "tgmc": cmd_tgmc, "heap": cmd_heap, "profile": cmd_profile, "load": cmd_load,
            "procs": lambda b: print(load_procs_report(b[0].split(","), int(b[1]) if len(b) > 1 else 40))}
    if not a or a[0] not in cmds:
        raise SystemExit(__doc__)
    cmds[a[0]](a[1:])


if __name__ == "__main__":
    sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
    import runcap
    runcap.start("perf")
    main(sys.argv[1:])
