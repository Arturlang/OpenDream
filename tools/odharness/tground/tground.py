"""tground: /tg/station round start on OpenDream with a player who readies through the lobby's Ready procs, then
60 s of game time; checks that the master controller stays healthy. See README.md.

    python -I tground.py [--game DIR] [--define NAME ...] [--max-dilation PCT] [--timeout SECS] [--keep]

--game: a tg copy (default env TGROUND_GAME, else E:/GithubRepos/_agent-copies/tg-mcqueue). Never the user's own
checkout. The copy is not written to but for data/ (tg's logs and saves) and the .dll copies in the work folder.
Exit 0 pass, 1 fail. The last line is "tground: OK ..." or "tground: FAIL ...".
"""
import json, os, re, shutil, subprocess, sys, time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import odh  # noqa: E402

DEFAULT_GAME = Path(os.environ.get("TGROUND_GAME", r"E:\GithubRepos\_agent-copies\tg-mcqueue"))
FORBIDDEN = [Path(r"E:\GithubRepos\tgstation")]  # the user's checkout: they play from it
OUT = odh.OUT / f"tground{odh.SLOT or ''}"
WORK = OUT / "world"  # set per game copy in main()
KNOWN = HERE / "known.json"
DME = "odround.dme"
MC_BAD = re.compile(r"MC: tick_budget sync error|MC: RunQueue failed|MC: CheckQueue failed|MC: SoftReset|"
                    r"MC crashed or runtimed|MC restarted")
RESULT_RX = re.compile(r"ODROUND result (.*)")
RUNTIME_RX = re.compile(r"runtime error: (.*)")


def opt(a, name, default=None):
    return a[a.index(name) + 1] if name in a else default


def make_work(game, extra=()):
    """Junctions to the game's folders (data/ too: its prefs and config load), the .dll files copied, and
    odround.dme = the game's tgstation.dme + the probe (+ extra probe files of this folder: tgdrift.py). Nothing is
    written to the game's root."""
    WORK.mkdir(parents=True, exist_ok=True)
    for entry in game.iterdir():
        if entry.name in (".git", "tmp") or entry.name.startswith("odround"):
            continue
        link = WORK / entry.name
        if entry.is_dir():
            if not link.exists():
                subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(entry)], capture_output=True, check=True)
        elif entry.suffix.lower() in (".dll", ".dm", ".dmf", ".toml") and (
                not link.exists() or link.stat().st_mtime < entry.stat().st_mtime):
            shutil.copy2(entry, link)
    if not (WORK / "data").exists():
        (game / "data").mkdir(exist_ok=True)
        subprocess.run(["cmd", "/c", "mklink", "/J", str(WORK / "data"), str(game / "data")], capture_output=True,
                       check=True)
    for name in ("odround_probe.dm", *extra):
        probe = WORK / name
        if not probe.exists() or probe.read_bytes() != (HERE / name).read_bytes():
            shutil.copy(HERE / name, probe)
    text = (game / "tgstation.dme").read_text("utf-8", "replace") + "".join(
        f'\n#include "{name}"' for name in ("odround_probe.dm", *extra)) + "\n"
    dme = WORK / DME
    if not dme.exists() or dme.read_text("utf-8", "replace") != text:
        dme.write_text(text, "utf-8")


def git_rev(game):
    r = subprocess.run(["git", "rev-parse", "HEAD"], cwd=game, capture_output=True, text=True)
    return r.stdout.strip() or "unknown"


def cause_key(msg):
    """A runtime's cause: its message with numbers masked"""
    return re.sub(r"\d+", "#", msg.strip())[:200]


def known_causes(rev):
    data = json.loads(KNOWN.read_text("utf-8")) if KNOWN.exists() else {}
    entries = data.get("any", []) + data.get(rev, [])
    return entries, rev in data


def round_logs(game, since):
    """runtime.log of the tg rounds started after since (data/logs/<y>/<m>/<d>/round-*)"""
    logs = []
    for p in (game / "data" / "logs").glob("*/*/*/round-*/runtime.log"):
        if p.parent.stat().st_ctime >= since - 5:
            logs.append(p)
    return logs


def main(a):
    game = Path(opt(a, "--game", str(DEFAULT_GAME))).resolve()
    if any(game == f.resolve() for f in FORBIDDEN):
        raise SystemExit(f"{game} is the user's own checkout: use a copy (README.md)")
    if not (game / "tgstation.dme").exists():
        raise SystemExit(f"{game}: no tgstation.dme")
    # 4% on a quiet machine (2026-12-10); other agents' loads can add much
    max_dil = float(opt(a, "--max-dilation", "50"))
    timeout = float(opt(a, "--timeout", "1200"))
    OUT.mkdir(parents=True, exist_ok=True)
    global WORK
    WORK = OUT / f"world_{game.name}"  # one per copy: its junctions point into that copy
    # --extra a.dm,b.dm: more probe files of this folder in the world (a check of one issue)
    make_work(game, extra=tuple(x for x in opt(a, "--extra", "").split(",") if x))
    rev = git_rev(game)

    # --define NAME (again for more): more compile defines, e.g. OPENDREAM_ENGINE_LIGHTING
    # --no-cbt: built as a play with no CBT was (TG-52: map editor icons, ERROR states on consoles)
    defines = ([] if "--no-cbt" in a else ["CBT"]) + [a[i + 1] for i, x in enumerate(a) if x == "--define"]
    fresh, why, record = odh.od_fresh(WORK / DME, defines)
    if not fresh:
        print(f"compiling {DME} ({why})...", flush=True)
        t0 = time.time()
        if odh.cmd_compile_od([str(WORK), DME, *sum((["-D", d] for d in defines), [])]) or not (WORK / DME).with_suffix(".json").exists():
            raise SystemExit("tground: FAIL OD compile failed")
        record()
        print(f"compiled in {time.time() - t0:.0f}s", flush=True)

    odh.cmd_stop(["od"])
    t_start = time.time()
    log = odh.OUT / "od_server.log"
    fails = []
    result = {}
    init_s = None
    try:
        # TGROUND_SERVER_CVARS / TGROUND_CVARS="k=v,k=v": more server / client cvars (measures, A/B runs)
        def env_cvars(name):
            return sum((["--cvar", c] for c in filter(None, os.environ.get(name, "").split(","))), [])
        odh.cmd_od_server([str(WORK), "--json", (WORK / DME).with_suffix(".json").name, "--wait", "-> Ready",
                           *env_cvars("TGROUND_SERVER_CVARS")])
        odh.cmd_od_client([str(WORK), "--no-wait", *env_cvars("TGROUND_CVARS")])
        rx_end = re.compile(r"ODROUND (DONE|FAIL.*)")
        while time.time() - t_start < timeout:
            text = log.read_text("utf-8", "replace") if log.exists() else ""
            m = rx_end.search(text)
            if m:
                break
            if not odh.alive(odh.load().get("od_server")):
                fails.append("server exited")
                break
            if MC_BAD.search(text) and "ODROUND result" not in text and "--keep-going" not in a:
                time.sleep(5)  # a few more lines for the report
                break
            time.sleep(2)
        else:
            fails.append(f"no ODROUND DONE in {timeout:.0f}s")
    finally:
        if "--keep" not in a:
            odh.cmd_stop(["od"])

    text = log.read_text("utf-8", "replace") if log.exists() else ""
    m = re.search(r"Initializations complete within ([\d.]+) seconds", text)
    init_s = float(m[1]) if m else None
    for ln in text.splitlines():
        if "ODROUND" in ln:
            print("  " + ln.split("world.log: ", 1)[-1])
    m = re.search(r"ODROUND FAIL (.*)", text)
    if m:
        fails.append(m[1])
    mc_lines = [ln for ln in text.splitlines() if MC_BAD.search(ln)]
    if mc_lines:
        fails.append(f"{len(mc_lines)} MC error lines, first: {mc_lines[0].split('world.log: ', 1)[-1][:200]}")
    m = RESULT_RX.search(text)
    if m:
        result = dict(kv.split("=", 1) for kv in m[1].split())
        if result["priority"] != result["initial"] or result["bad_priority_samples"] != "0":
            fails.append(f"SSticker.priority changed: {result['priority']} (initial {result['initial']}, "
                         f"{result['bad_priority_samples']} bad samples)")
        if int(result["iterations"]) < 100:
            fails.append(f"MC iteration advanced only {result['iterations']} in {result['game_ds']} ds")
        if float(result["dilation"]) > max_dil:
            fails.append(f"time dilation {result['dilation']}% over {max_dil:.0f}%")
    elif not fails:
        fails.append("no ODROUND result line")
    if "ODROUND spawned" in text and "living=1" not in text:
        fails.append("the player did not spawn as a living mob")

    # Runtimes by cause, against the known list
    counts = {}
    logs = round_logs(game, t_start)
    if not logs:
        fails.append("no tg runtime.log of this round under data/logs")
    for p in logs:
        for ln in p.read_text("utf-8", "replace").splitlines():
            rm = RUNTIME_RX.search(ln)
            if rm:
                k = cause_key(rm[1])
                counts[k] = counts.get(k, 0) + 1
    entries, rev_listed = known_causes(rev)
    new = {k: n for k, n in counts.items() if not any(re.search(e["cause"], k) for e in entries)}
    for k, n in sorted(counts.items(), key=lambda x: -x[1]):
        print(f"  {'NEW ' if k in new else 'known'} {n:4}  {k[:160]}")
    if new:
        fails.append(f"{len(new)} new runtime causes")
    if not rev_listed:
        print(f"  note: no known-list entry for tg {rev[:11]}; only the 'any' entries apply")

    init = f"{init_s:.0f}s" if init_s is not None else "?"
    summary = (f"tg {rev[:11]}, init {init}, {len(logs)} round log(s), runtimes {sum(counts.values())} ({len(counts)} causes, {len(new)} new), "
               f"dilation {result.get('dilation', '?')}%, MC iterations {result.get('iterations', '?')}")
    if fails:
        for f in fails:
            print(f"  ! {f}")
        print(f"tground: FAIL {summary}")
        return 1
    print(f"tground: OK {summary}")
    return 0


if __name__ == "__main__":
    import runcap
    runcap.start("tground")
    sys.exit(main(sys.argv[1:]))
