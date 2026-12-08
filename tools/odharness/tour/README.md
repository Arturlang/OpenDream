# TGMC tour

One scripted walk through TGMC, each step captured on OpenDream and compared with the same step on BYOND.
It finds what a player would see: wrong overlays, animations, prompts, TGUI windows, the right-click menu.

    python -I tour.py              # OpenDream only (about 4 minutes); compare with the stored BYOND captures
    python -I tour.py --no-build   # the same, without building OpenDream first
    python -I tour.py --report     # make the report again from the captures on disk
    python -I tour.py --golden     # run BYOND and store its captures
    python -I tour.py --tgui       # lobby, spawn, then the TGUI windows only (about 2 minutes); out/tour_tgui
    python -I tour.py --tguifilm   # as --tgui, and each window's open as a framedump film (<step>_open/dump)
    python -I tour.py --until lobby_preferences_xeno   # stop after that step (here: the lobby steps only)
    python -I tour.py --looks      # no lobby, no sound: runechat, order designator copies, fullscreen overlays,
                                   # foam, metal foam, shuttle dust, transit parallax (playtest 2026-12-05); out/tour_looks.
                                   # BYOND: OD_TOUR_GOLDEN=E:\ToolData\AI-tools\opendream\tour_golden_looks with --golden

Run `--golden` only when BYOND, TGMC or the steps change. It uses the real mouse for the right-click menu steps
(BYOND's menu is a native menu), so DreamSeeker must be on top and not covered; the other steps need no focus.
The OpenDream run uses no real mouse or keyboard: the test probe does the clicks.

Output: `out/tour/od/<nn>_<step>/` and `out/tour/report.html` (OpenDream left, BYOND right, worst first).
BYOND captures: `E:\ToolData\AI-tools\opendream\tour_golden` (`OD_TOUR_GOLDEN`); they are game screenshots and
stay out of the repository.

Multi-z steps (`--ship multiz_debug`) also keep `screen.json` (the probe's sprites, in draw order) and `tiles.txt`
(the client's tile sight around the eye: `.` seen, `#` opaque, space hidden; and the entities that made a tile
opaque).
`TOUR_PROBE_STEPS="spawn,ghost"` keeps the same for other steps; with `TOUR_DEBUG_PLANES` they also get a shot of
each plane alone.

Steps with `preferences` in the name also keep `mapscreen_player_pref_map.json` (what the character preview map
draws) and fail when it has fewer than the 4 figures. The lobby steps open the preferences as the Setup Character
button does, again after a close, and with a marine and a xenomorph job (TGMC shows a larva then). Their BYOND
captures were recorded on their own (`--golden --until lobby_preferences_xeno` with `OD_TOUR_GOLDEN` set to another
folder, `tour_golden_lobby`; a full `--golden` deletes the folder first) and copied into the golden folder. BYOND
shows the preferences as a separate window (popup_0.png); OD draws it in the main window. `TOUR_MAPSCREEN="name,..."` dumps other map controls on popup steps.

## TGMC checkout

The tour uses its own git worktree of TGMC, so work in progress in the main checkout cannot break it:

    cd E:\GithubRepos\TerraGov-Marine-Corps
    git worktree add ..\TerraGov-Marine-Corps-odtour -b od-tour <a commit that compiles>

Copy the ignored build outputs in once: `rust_g64.dll`, `tgui/public/*.bundle.*`, `data/player_saves`.
`OD_TOUR_GAME` names another folder. `tour.py` writes `odtour.dme` and `odtour_*.dm` there (git-excluded).

## Steps

`tour.dm` is the director. It runs on the server for the first player and does each step itself (spawn, turn,
animate, open a prompt or a TGUI window), then writes `STEP <n> <name> <kind> <arg>` to `tour_<engine>.log` and
waits until `tour_<engine>.go` holds that number. Kinds:

| Kind | The runner does |
|---|---|
| `shot` | captures the main window |
| `film` | writes go, then films `<arg>` ms; the report shows a strip of the part that moves. On OD it also keeps `detail.txt`: per drawn frame the ms, the eye, its drawn place (a glide shows as places between tiles), its sprites and the screen sprites with a texture / all |
| `popup` | captures the main window and each other window; closes `input()` and `alert()` prompts |
| `menu` | right clicks the tile `<arg>` (dx,dy from the player), records the entries and each entry's verbs |
| `say` | OD: runs TGMC's T macro command, checks the say box shows with the keyboard, presses Esc (no click) and checks it hides (`say.json`); BYOND: a shot |

The body swap films (`ghost_swap`, `body_swap`, `ghost_again`, `take_swap`, `fresh_body`) walk the new body 4 steps right after the swap (client/Move, as a held key) and log `length(client.screen)` for the first ticks (`NOTE` lines in the log). The swaps are the ones an admin makes: the Aghost verb out and back in, Give Mob (`take_over`) from the admin ghost, and `spatial_agent`: a ctrl-shift click on the own ghost (`CtrlShiftClickOn`, called on the server with `usr` set), which makes a dressed human, gives it the key and deletes the ghost in one tick. The client is an admin through TGMC's `LOCALHOST_RANK` (log line `NOTE admin: yes`).

A cold resource cache without touching the shared one: `TOUR_CVARS="opendream.rsc_cache=RscCacheTour"` (client cvars, comma separated; delete that folder first) and `TOUR_SERVER_CVARS="opendream.preload_rate=0,net.fakelagmin=0.05"` (no preload, 50 ms lag). With the preload on, a quick tour has all files on disk before the swaps.
BYOND captures of the `--quick` steps (spatial_agent included; BYOND waits 1.5 s longer before that swap so its film shows it): `E:\ToolData\AI-tools\opendream\tour_golden_quick`, made with `OD_TOUR_GOLDEN` set to that folder (`--golden` deletes the folder first: never run it on `tour_golden` with `--quick`).

The film shots (PrintWindow) start late and miss frames: the swap is often over before the first shot. `TOUR_FRAMEDUMP="ghost_swap,body_swap"` takes those film steps with the probe's `framedump` instead: every frame the client drew, as the GPU drew it, in `<step>/dump/<frame>_<ms>.png` (a frame the same as the one before is only listed in `index.txt`; at most 150 kept).
The stored BYOND films of the swap steps do not show the swap (it came before the first shot).

The player's body gets a fixed face (long red hair, blue eyes, no beard): TGMC gives each new human a random look, so
the engines showed different hair and skin, and a grey-haired body made OD's ghost look grey. `ghost_apart` is the
admin ghost a tile east of its body, so its look (alpha 127, the body's overlays) is seen alone. After the aghost the
log has `LOOK ghost` and `LOOK body` lines (icon, alpha, color, flags, plane, layer of the atom and each overlay; the
same on both engines). Captures recorded before the fixed face show other faces.

To add a step, add the action and a `tour_step("name", "kind")` line to `tour_run()`, then record `--golden`.

## What is compared

- Main window and film strip: the share of pixels that differ clearly.
- Popups: title and size of each window. BYOND's TGUI windows are separate windows; OpenDream draws them
  inside the main window, so those are compared by eye in the report.
- Menu: the entries and the verbs of each entry (`menu.json`).

The two engines do not start from the same random state (round tips, names of spawned crew), so a few percent
of difference is normal. Read the report, do not gate on the number yet.
