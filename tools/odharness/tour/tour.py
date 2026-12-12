"""TGMC tour: one scripted walk through the game on OpenDream, each step captured and compared with BYOND.

    python -I tour.py                 # OpenDream only; compare with the stored BYOND captures
    python -I tour.py --golden        # run BYOND instead and store its captures (only when BYOND or the tour changes)
    python -I tour.py --no-build      # do not build OpenDream first
    python -I tour.py --report        # only make the report again from the captures on disk
    python -I tour.py --ship multiz_debug   # that ship map (multi-z steps); out/tour_<ship>, golden <GOLDEN>_<ship>
    python -I tour.py --quick         # spawn, body swaps and multi-z only, for a fast check; out/<tour>_quick
    python -I tour.py --tgui          # spawn, then the TGUI windows only; out/<tour>_tgui
    python -I tour.py --looks         # spawn, then the looks of the playtest (runechat, orders, fullscreens, foam, dust, transit)
    python -I tour.py --tguifilm      # as --tgui, and every frame of each window's open (<step>_open/dump)
    python -I tour.py --until NAME   # stop after the step NAME (lobby_preferences_again: the lobby steps only)

The steps are in tour.dm (the director, added to a TGMC debug build in the smoke test's work folder). No real
mouse or keyboard is used on OpenDream. Output: out/tour/od/<step>/, out/tour/report.html. BYOND captures:
GOLDEN (outside the repository; they are screenshots of the game).
"""
import json, os, re, shutil, subprocess, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
H = HERE.parent
sys.path.insert(0, str(H))
sys.path.insert(0, str(H / "smoke"))
import smoke  # noqa: E402
from probe import Probe, ProbeError, slot_name, state_file  # noqa: E402

OUT = H / "out"
TOUR = OUT / "tour"
# Its own TGMC worktree (branch od-tour), so work in progress in the main checkout does not break the tour
GAME = Path(os.environ.get("OD_TOUR_GAME", r"E:\GithubRepos\TerraGov-Marine-Corps-odtour"))
GOLDEN = Path(os.environ.get("OD_TOUR_GOLDEN", r"E:\ToolData\AI-tools\opendream\tour_golden"))
PROMPT_DIR = Path(os.environ["APPDATA"]) / "Space Station 14" / "data" / slot_name("odprompt")
SIZE = (1280, 800)
STEP_TIMEOUT = int(os.environ.get("TOUR_STEP_TIMEOUT", "120"))  # BYOND's TGMC boot can take longer on a busy machine
UNTIL = None  # --until NAME


def odh(*args, check=True):
    r = subprocess.run([sys.executable, "-I", str(H / "odh.py"), *map(str, args)], capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    if r.returncode and check:
        raise RuntimeError(f"odh {' '.join(map(str, args))} failed:\n{r.stdout[-1500:]}{r.stderr[-1500:]}")
    return r.stdout


def make_world():
    """odtour.dme in the tour's TGMC worktree: tgmc.dme plus the director"""
    work = GAME
    if not (work / "tgmc.dme").exists():
        raise SystemExit(f"no TGMC at {work}: make the worktree (see README.md) or set OD_TOUR_GAME")
    game = smoke.GAME
    text = (work / "tgmc.dme").read_text("utf-8", "replace") + "\n"
    for f in ("roundstart.dm", "tour.dm"):
        shutil.copy(HERE / f, work / f"odtour_{f}")
        text += f'#include "odtour_{f}"\n'
    dme = work / "odtour.dme"
    if not dme.exists() or dme.read_text("utf-8", "replace") != text:
        dme.write_text(text, "utf-8")
    saves = game / "data" / "player_saves"
    if saves.exists() and not (work / "data" / "player_saves").exists():
        shutil.copytree(saves, work / "data" / "player_saves")
    return work


def windows(engine):
    """[(title, w, h, hwnd)] of the client's top-level windows, largest first"""
    found = []
    for line in odh("windows", engine).splitlines():
        m = re.match(r"'(.*)' (\d+)x(\d+) at \S+ hwnd=(\d+)", line)
        if m:
            found.append((m.group(1), int(m.group(2)), int(m.group(3)), int(m.group(4))))
    return sorted(found, key=lambda w: -w[1] * w[2])


def shot(engine, target, hwnd=None):
    odh("shot", "tourtmp", engine, *(["--title", f"hwnd:{hwnd}"] if hwnd else []))
    shutil.move(OUT / f"tourtmp_{engine}.png", target)


def capture_windows(engine, folder, popups):
    """The main window, and with popups each other window of the client (BYOND's TGUI windows have no title, so
    they go by handle). Returns the popups' handles."""
    shot(engine, folder / "main.png")
    meta, handles = [], []
    if popups:
        for i, (title, w, h, hwnd) in enumerate(windows(engine)[1:]):
            if w < 100 or h < 60:
                continue
            try:
                shot(engine, folder / f"popup_{i}.png", hwnd)
                meta.append({"file": f"popup_{i}.png", "title": title, "w": w, "h": h})
                handles.append(hwnd)
            except RuntimeError as e:
                meta.append({"title": title, "error": str(e)[:200]})
    (folder / "windows.json").write_text(json.dumps(meta, indent=1), "utf-8")
    return handles


def close_prompts(engine, handles):
    """Close the open input() and alert() prompts: the director cannot"""
    if engine == "od":
        try:
            prompts = json.loads((PROMPT_DIR / "prompts.json").read_text("utf-8")).get("prompts", [])
        except (OSError, ValueError):
            prompts = []
        if prompts:
            (PROMPT_DIR / "answer.txt").write_text("".join(f"{p['id']}\tsubmit\n" for p in prompts), "utf-8")
            time.sleep(0.5)
    else:
        # An alert has no close box: press its default button. WM_CLOSE for the rest.
        pid = json.loads(state_file(H / "state.json").read_text())["by_client"]
        subprocess.run(["pwsh", "-NoProfile", "-File", str(H / "win32.ps1"), "dlgdo", "-ProcessId", str(pid),
                        "-Seq", "submit"], capture_output=True)
        for hwnd in handles:
            odh("close", "by", "--title", f"hwnd:{hwnd}", check=False)


def byond_menu(folder, dx, dy):
    """BYOND's right-click menu on the tile dx,dy from the player. It is a native menu: this uses the real mouse
    (a right click, then it points at each entry for its submenu) and screen shots, so DreamSeeker must be on top.
    Returns the same shape as the OpenDream probe: items, verbs for each item, and sizes."""
    tree = odh("tree", "by")
    (folder / "tree.txt").write_text(tree, "utf-8")
    client = re.search(r"client=(\d+)x(\d+)", tree)
    cw, ch = int(client.group(1)), int(client.group(2))
    # The map: the largest child that starts at the left edge
    best = None
    for m in re.finditer(r"pos=(-?\d+),(-?\d+) size=(\d+)x(\d+)", tree):
        x, y, w, h = map(int, m.groups())
        if x < 20 and cw * 0.4 < w < cw * 0.95 and h > ch * 0.5 and (best is None or w * h > best[2] * best[3]):
            best = (x, y, w, h)
    if best is None:
        raise RuntimeError("no map control in the BYOND window tree")
    x, y, w, h = best
    tile = min(w / 608, h / 480) * 32
    odh("click", "by", round(x + w / 2 + dx * tile), round(y + h / 2 - dy * tile), "--right")
    time.sleep(0.6)
    shots = folder / "menus"
    menus = json.loads(odh("menus", "by", shots).strip().splitlines()[-1])
    if not menus:
        return {"open": False, "items": [], "verbs": []}
    top = menus[0]
    shutil.copy(top["file"], folder / "menu.png")
    result = {"open": True, "items": top["items"], "w": top["w"], "h": top["h"], "verbs": [], "verb_sizes": []}
    rows = max(len(top["items"]), 1)
    for i in range(rows):
        odh("cursor", "by", round(top["x"] + top["w"] / 2), round(top["y"] + (i + 0.5) * top["h"] / rows))
        time.sleep(0.6)
        now = json.loads(odh("menus", "by", shots).strip().splitlines()[-1])
        sub = [m for m in now if (m["x"], m["y"]) != (top["x"], top["y"])]
        result["verbs"].append(sub[0]["items"] if sub else None)
        result["verb_sizes"].append([sub[0]["w"], sub[0]["h"]] if sub else None)
        if sub:
            shutil.copy(sub[0]["file"], folder / f"submenu_{i}.png")
    odh("key", "by", "{ESC}", check=False)
    odh("key", "by", "{ESC}", check=False)
    shutil.rmtree(shots, ignore_errors=True)
    return result


def film_strip(frames_dir, target):
    """A strip of the part of the window that changes, one frame each 250 ms. Returns the motion: the share of that
    part's pixels that differ from the first frame, at its largest."""
    from PIL import Image, ImageChops
    files = sorted(frames_dir.glob("*.png"))
    if len(files) < 2:
        return 0.0
    picks, last = [], -10 ** 9
    for f in files:
        if int(f.stem) - last >= 250:
            picks.append(f)
            last = int(f.stem)
    images = [Image.open(f).convert("RGB") for f in picks]
    box = None
    for im in images[1:]:
        b = ImageChops.difference(images[0], im).point(lambda v: 255 if v > 24 else 0).getbbox()
        if b:
            box = b if box is None else (min(box[0], b[0]), min(box[1], b[1]), max(box[2], b[2]), max(box[3], b[3]))
    if box is None:
        images[0].resize((images[0].width // 4, images[0].height // 4)).save(target)
        return 0.0
    box = (max(box[0] - 8, 0), max(box[1] - 8, 0), min(box[2] + 8, images[0].width), min(box[3] + 8, images[0].height))
    crops = [im.crop(box) for im in images]
    motion = 0.0
    for c in crops[1:]:
        d = ImageChops.difference(crops[0], c).convert("L").point(lambda v: 255 if v > 24 else 0)
        motion = max(motion, d.histogram()[255] / (c.width * c.height))
    strip = Image.new("RGB", (sum(c.width for c in crops) + 2 * (len(crops) - 1), crops[0].height), (255, 0, 255))
    x = 0
    for c in crops:
        strip.paste(c, (x, 0))
        x += c.width + 2
    strip.save(target)
    return motion


def run(engine, work, build):
    name = "od" if engine == "od" else "byond"
    out = TOUR / name
    shutil.rmtree(out, ignore_errors=True)
    out.mkdir(parents=True)
    log, go = work / f"tour_{name}.log", work / f"tour_{name}.go"
    log.unlink(missing_ok=True)
    go.write_text("0", "utf-8")

    probe = None
    if engine == "od":
        probe = Probe("odprobe", timeout=20)
        odh("play", work, "--dme", "odtour.dme", *([] if build else ["--no-build"]), "--cvar", probe.cvar,
            "--cvar", f"opendream.test_prompt_dir={slot_name('odprompt')}",
            # TOUR_CVARS="opendream.rsc_cache=RscCacheTour" (client), TOUR_SERVER_CVARS="net.fakelagmin=0.05"
            *sum((["--cvar", c] for c in filter(None, os.environ.get("TOUR_CVARS", "").split(","))), []),
            *sum((["--server-cvar", c] for c in filter(None, os.environ.get("TOUR_SERVER_CVARS", "").split(","))), []))
    else:
        odh("stop", "by")
        dmb = work / "odtour.dmb"
        newest = max(f.stat().st_mtime for f in (work / "odtour.dme", work / "odtour_tour.dm"))
        # CBT as TGMC's own build (see odh.game_defines); the mark tells a dmb made without it
        mark = work / "odtour.dmb.defines"
        if not dmb.exists() or dmb.stat().st_mtime < newest or not mark.exists() or mark.read_text("utf-8") != "CBT":
            print("compiling with BYOND...", flush=True)
            print(odh("compile-by", work, "odtour.dme", "-D", "CBT")[-400:])
            mark.write_text("CBT", "utf-8")
        odh("by-server", work, "odtour.dmb")
        time.sleep(5)
        odh("by-client")
    odh("place", engine, *SIZE)

    done, steps, t_last = 0, [], time.time()
    while True:
        lines = log.read_text("utf-8", "replace").splitlines() if log.exists() else []
        if "DONE" in lines:
            break
        pending = [l for l in lines if l.startswith("STEP ")][done:]
        if not pending:
            if time.time() - t_last > STEP_TIMEOUT:
                print(f"  timeout after step {done} ({steps[-1]['name'] if steps else 'start'})")
                break
            time.sleep(0.3)
            continue
        parts = pending[0].split(" ", 4)
        n, step, kind, arg = int(parts[1]), parts[2], parts[3], parts[4] if len(parts) > 4 else ""
        folder = out / f"{n:02d}_{step}"
        folder.mkdir()
        info = {"n": n, "name": step, "kind": kind}
        t0 = time.time()
        try:
            if kind == "film" and probe and (step.endswith("_open") or
                                             step in os.environ.get("TOUR_FRAMEDUMP", "").split(",")):
                # TOUR_FRAMEDUMP="ghost_swap,body_swap": every frame the client drew, in place of the film shots
                go.write_text(str(n), "utf-8")
                info["framedump"] = probe.framedump(int(arg) * 240 // 1000)
                shutil.rmtree(folder / "dump", ignore_errors=True)
                shutil.copytree(probe.dir / "framedump", folder / "dump")
            elif kind == "film":
                # On OD the probe also checks each drawn frame (a flash of one frame falls between film shots)
                watch = {}
                if probe:
                    import threading
                    t = threading.Thread(target=lambda: watch.update(probe.framewatch(int(arg) * 240 // 1000)))
                    t.start()
                go.write_text(str(n), "utf-8")
                odh("film", engine, int(arg), "tourfilm")
                if probe:
                    t.join()
                    info["frames"] = {k: watch.get(k) for k in ("frames", "not_drawn", "no_plane_master", "runs")}
                    info["frames"]["lost"] = (watch.get("lost") or [])[:40]
                    info["frames"]["info"] = (watch.get("info") or [])[:200]
                    # Per frame: ms, eye, its drawn place (glide), eye sprites and screen sprites with a texture
                    (folder / "detail.txt").write_text("".join(x + "\n" for x in watch.get("detail") or []), "utf-8")
                frames = OUT / f"tourfilm_{engine}"
                info["motion"] = round(film_strip(frames, folder / "strip.png"), 4)
                shutil.rmtree(folder / "frames", ignore_errors=True)
                shutil.move(frames, folder / "frames")
            elif kind == "say":
                # T as TGMC's Any macro sends it: the say box must take the keyboard, and Esc (no click) close it
                if probe:
                    say = {}
                    probe.command('KeyDown T 0 0 0 0')  # the macro adds mouse pos and map size
                    probe.command('KeyUp T 0 0 0 0')
                    for _ in range(30):
                        say["focus"] = probe.focus().get("focus")
                        say["shown"] = probe.winget("tgui_say", "is-visible")
                        if say["focus"] == "tgui_say.browser" and say["shown"] == "true":
                            break
                        time.sleep(0.1)
                    time.sleep(0.3)
                    capture_windows(engine, folder, False)
                    say["focus_before_esc"] = probe.focus().get("focus")
                    probe.keys("{ESC}")
                    for _ in range(30):
                        say["after_esc"] = probe.winget("tgui_say", "is-visible")
                        if say["after_esc"] == "false":
                            break
                        time.sleep(0.1)
                    (folder / "say.json").write_text(json.dumps(say, indent=1), "utf-8")
                    if say["focus"] != "tgui_say.browser" or say["after_esc"] != "false":
                        info["error"] = f"say box: {say}"
                else:
                    capture_windows(engine, folder, False)
            elif kind == "menu":
                dx, dy = map(int, arg.split(","))
                if probe:
                    s = probe.screen()
                    menu = probe.context(s["width"] / 2 + 32 * dx, s["height"] / 2 - 32 * dy)
                    menu["verbs"] = [probe.context_item(i).get("verbs") for i in range(len(menu.get("items", [])))]
                    time.sleep(0.3)
                    capture_windows(engine, folder, False)
                    probe.context_close()
                    (folder / "menu.json").write_text(json.dumps(menu, indent=1), "utf-8")
                    # The player's way (T31): Shift and a right click through the input manager, a pause, then the
                    # first letter of the last entry must highlight the first entry with it (and open its verbs when
                    # it is the only one)
                    keys = {}
                    probe.send("mouse", s["width"] / 2 + 32 * dx, s["height"] / 2 - 32 * dy, "right", "shift")
                    time.sleep(1.5)
                    keys["focus"] = probe.focus()
                    keys["menus"] = probe.menus()
                    items = keys["menus"][0]["items"] if keys["menus"] else []
                    if items:
                        probe.keys(items[-1][0].lower())
                        time.sleep(0.5)
                        keys["after"] = probe.menus()
                        keys["focus_after"] = probe.focus()
                        same = [i for i, x in enumerate(items) if x[:1].lower() == items[-1][0].lower()]
                        if not keys["after"] or keys["after"][0]["hilite"] != same[0] or \
                                (len(same) == 1) != (len(keys["after"]) == 2):
                            info["error"] = f"letter {items[-1][0].lower()!r} in the menu: {keys}"[:300]
                    else:
                        info["error"] = f"shift right click opened no menu: {keys}"[:300]
                    probe.context_close()
                    (folder / "menu_keys.json").write_text(json.dumps(keys, indent=1), "utf-8")
                else:
                    (folder / "menu.json").write_text(json.dumps(byond_menu(folder, dx, dy), indent=1), "utf-8")
            else:
                # TOUR_PROBE_STEPS="spawn,ghost": those steps also keep screen.json, tiles.txt and plane shots
                if probe and (step.startswith("multiz") or step in os.environ.get("TOUR_PROBE_STEPS", "").split(",")):
                    (folder / "screen.json").write_text(json.dumps(probe.screen()), "utf-8")
                    tiles = probe.tiles()
                    (folder / "tiles.txt").write_text("\n".join(tiles["rows"] + ["", "opaque entities:"] + tiles.get("opaque", [])) + "\n", "utf-8")
                    # TOUR_DEBUG_PLANES="-206,-150": a shot of each plane alone (cvar opendream.debug_plane)
                    for plane in filter(None, os.environ.get("TOUR_DEBUG_PLANES", "").split(",")):
                        probe.set_cvar("opendream.debug_plane", int(plane))
                        time.sleep(0.4)
                        odh("shot", "tourtmp", engine)
                        shutil.copy(OUT / f"tourtmp_{engine}.png", folder / f"plane_{plane}.png")
                    if os.environ.get("TOUR_DEBUG_PLANES"):
                        probe.set_cvar("opendream.debug_plane", -2147483648)
                handles = capture_windows(engine, folder, kind == "popup")
                # TOUR_MAPSCREEN="player_pref_map": what each such map control draws, for popup steps
                if probe and kind == "popup":
                    controls = set(filter(None, os.environ.get("TOUR_MAPSCREEN", "").split(",")))
                    # The character preview must show the 4 figures (it was black on OD)
                    if "preferences" in step:
                        controls.add("player_pref_map")
                    for control in controls:
                        try:
                            got = probe.mapscreen(control)
                        except ProbeError as e:
                            got = {"error": str(e)}
                        (folder / f"mapscreen_{control}.json").write_text(json.dumps(got, indent=1), "utf-8")
                        if control == "player_pref_map" and len(got.get("sprites", [])) < 4:
                            info["error"] = f"character preview: {len(got.get('sprites', []))} sprites, want 4"
                if kind == "popup" and not step.startswith("tgui"):
                    close_prompts(engine, handles)
        except (RuntimeError, ProbeError) as e:
            info["error"] = str(e)[:300]
        if kind != "film":
            go.write_text(str(n), "utf-8")
        info["secs"] = round(time.time() - t0, 1)
        steps.append(info)
        print(f"  {n:02d} {step:22} {kind:5} {info.get('error', '')}", flush=True)
        done += 1
        t_last = time.time()
        if step == UNTIL:
            break
    (out / "steps.json").write_text(json.dumps(steps, indent=1), "utf-8")
    odh("stop", "od" if engine == "od" else "by", check=False)
    return steps


def image_diff(a, b):
    """Share of pixels that differ clearly, after both are brought to the same size"""
    from PIL import Image, ImageChops
    ia, ib = Image.open(a).convert("RGB"), Image.open(b).convert("RGB")
    if ia.size != ib.size:
        ib = ib.resize(ia.size)
    d = ImageChops.difference(ia, ib).convert("L").point(lambda v: 255 if v > 40 else 0)
    return d.histogram()[255] / (ia.width * ia.height)


def report():
    od, by = TOUR / "od", GOLDEN
    rows, summary = [], []
    # By step name: a new step moves the numbers of the later ones
    by_name = {p.name.split("_", 1)[1]: p for p in by.iterdir() if p.is_dir() and "_" in p.name} if by.exists() else {}
    for folder in sorted(p for p in od.iterdir() if p.is_dir()):
        ref = by_name.get(folder.name.split("_", 1)[1], by / folder.name)
        cells, score, notes = [], None, []
        names = sorted({f.name for d in (folder, ref) if d.exists() for f in d.glob("*.png")})
        for img in names:
            a, b = folder / img, ref / img
            diff = image_diff(a, b) if a.exists() and b.exists() else None
            if diff is not None and img in ("main.png", "strip.png"):
                score = diff
            cells.append((img, a if a.exists() else None, b if b.exists() else None, diff))
        for meta_name in ("windows.json", "menu.json"):
            ma, mb = folder / meta_name, ref / meta_name
            if ma.exists() and mb.exists():
                ja, jb = json.loads(ma.read_text("utf-8")), json.loads(mb.read_text("utf-8"))
                if meta_name == "windows.json":
                    ta = sorted((w.get("title"), w.get("w"), w.get("h")) for w in ja)
                    tb = sorted((w.get("title"), w.get("w"), w.get("h")) for w in jb)
                    if ta != tb:
                        notes.append(f"popup windows differ: OD {ta}, BYOND {tb}")
                else:
                    # BYOND's entries are owner-drawn (no text to read): compare the count and each verb list
                    if len(ja.get("items", [])) != len(jb.get("items", [])):
                        notes.append(f"menu: {len(ja.get('items', []))} entries, BYOND {len(jb.get('items', []))}")
                    for i, (va, vb) in enumerate(zip(ja.get("verbs", []), jb.get("verbs", []))):
                        if va != vb:
                            extra = [v for v in va or [] if v not in (vb or [])]
                            missing = [v for v in vb or [] if v not in (va or [])]
                            notes.append(f"menu entry {i} ({(ja.get('items') or ['?'] * (i + 1))[i]}): "
                                         f"OD only {extra}, BYOND only {missing}"
                                         + ("" if extra or missing else ", order differs"))
            elif ma.exists() and meta_name == "menu.json":
                notes.append("menu (OD): " + json.dumps(json.loads(ma.read_text("utf-8")))[:600])
        rows.append((folder.name, cells, score, notes))
        summary.append((folder.name, score, notes))

    def rel(p):
        return p.as_uri() if p else ""

    html = ["<!doctype html><meta charset='utf-8'><title>TGMC tour</title><style>body{font:14px sans-serif;"
            "background:#181818;color:#ddd;margin:16px}img{max-width:100%;border:1px solid #444}table{width:100%;"
            "border-collapse:collapse}td{vertical-align:top;padding:4px;width:50%}h2{margin:24px 0 4px}"
            ".bad{color:#ff7070}.ok{color:#80d080}.note{color:#e0c060}</style><h1>TGMC tour: OpenDream (left), BYOND (right)</h1>"]
    for name, cells, score, notes in sorted(rows, key=lambda r: -(r[2] or 0)):
        cls = "bad" if (score or 0) > 0.05 else "ok"
        html.append(f"<h2>{name} <span class='{cls}'>{'' if score is None else f'{score:.1%} of pixels differ'}</span></h2>")
        html += [f"<div class='note'>{n}</div>" for n in notes]
        html.append("<table>")
        for img, a, b, diff in cells:
            d = "" if diff is None else f" ({diff:.1%})"
            html.append(f"<tr><td>{img}{d}<br>{f'<img src={rel(a)!r}>' if a else '(none on OpenDream)'}</td>"
                        f"<td>&nbsp;<br>{f'<img src={rel(b)!r}>' if b else '(none on BYOND)'}</td></tr>")
        html.append("</table>")
    (TOUR / "report.html").write_text("\n".join(html), "utf-8")
    print(f"report: {TOUR / 'report.html'}")
    for name, score, notes in summary:
        print(f"  {name:28} {'  -  ' if score is None else f'{score:6.1%}'} {'; '.join(notes)[:150]}")


def set_ship(a):
    """--ship NAME: the ship map from _maps/NAME.json (multiz_debug for the multi-z steps), its own output and golden"""
    global TOUR, GOLDEN
    ship = a[a.index("--ship") + 1] if "--ship" in a else None
    next_ship = GAME / "data" / "next_ship.json"
    if ship:
        TOUR = OUT / f"tour_{ship}"
        GOLDEN = GOLDEN.parent / f"{GOLDEN.name}_{ship}"
        if "--report" not in a:
            next_ship.write_text((GAME / "_maps" / f"{ship}.json").read_text("utf-8"), "utf-8")
    elif "--report" not in a:
        next_ship.unlink(missing_ok=True)
    if "--tguifilm" in a and "--tgui" not in a:
        a.append("--tgui")
    for flag in ("quick", "tgui", "tguifilm", "looks"):
        mark = GAME / f"odtour_{flag}.txt"
        if f"--{flag}" in a:
            TOUR = OUT / f"{TOUR.name}_{flag}"
            mark.write_text("1", "utf-8")
        else:
            mark.unlink(missing_ok=True)


def main(a):
    global UNTIL
    UNTIL = a[a.index("--until") + 1] if "--until" in a else None
    set_ship(a)
    if "--report" not in a:
        work = make_world()
        if "--golden" in a:
            run("by", work, False)
            shutil.rmtree(GOLDEN, ignore_errors=True)
            shutil.copytree(TOUR / "byond", GOLDEN)
            print(f"BYOND captures stored in {GOLDEN}")
            return
        run("od", work, "--no-build" not in a)
    report()


if __name__ == "__main__":
    import runcap
    runcap.start("tour")
    main(sys.argv[1:])
