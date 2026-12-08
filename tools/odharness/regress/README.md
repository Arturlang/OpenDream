# Regression worlds

One small world per bug found in a real game (TGMC, tgstation, ...). Each one runs headless on OpenDream
and its output is compared with the BYOND result, so a fix that breaks again shows up at once.

    python -I regress.py                  # all cases on OD, compare with golden/
    python -I regress.py atom_exit_override
    python -I regress.py <case> --golden  # run BYOND first and save its result as golden/<case>.txt

Run it after a change to DMStandard or the runtime, next to the parity suites. A full run takes a few
seconds per case.

## Add a case

1. Make `cases/<name>/case.dm`. Write `/proc/regress_run()` and call `regress_log(name, value)` for each
   value to check. `lib.dm` gives a 10x10x1 map and writes `#DONE` after `regress_run()` returns.
2. Put the game code that caused the bug in the case (a global override is fine: each case is its own
   world). Start the file with a comment: what broke, in which game, and why.
3. Run with `--golden` to save the BYOND result, then without it to check OD.
4. Make sure the case fails without the fix (for DMStandard, copy the old file into
   `bin/DMCompiler/DMStandard` and run again; rebuild the compiler to put the new file back).

## Cases

| Case | Bug |
|---|---|
| `atom_exit_override` | Game overrides `/atom/Enter()`/`/atom/Exit()` without `..()`. DMStandard had turf rules in `/turf/Exit()`, below the game override, so `Uncross()` of contents still ran and TGMC moves failed (WASD, throw). |
| `tgmc_screen_snippets` | Probe of TGMC screen code (buildmode grid maths, atom colour lists). Passes; kept as a guard. |
| `world_cpu_average` | world.cpu was the last tick only (5000 after TGMC's 2.5 s marine spawn; stoplag() then slept 50 times longer). BYOND gives the mean of the last 16 ticks. |
| `od_grid` | OD only, golden written by hand: `/datum/od_grid` (shuttle grids, stage 3). A ship made from host turfs (turfs, vars, areas, contents move; host cells reset), pose reads, `get_host_turf`/`get_ship_turf` at 0, 90 and 30 degrees, flight by `set_velocity`/`set_input`, brake, the host edge hook, read-only vars, landing by `release()` at a quarter turn, level reuse, `del`. Since stage 4 the block form is made docked: the case undocks it first. |
| `od_dock` | OD only, golden by hand: docking (stage 4). A 5x5 ship with a door on each side docks at a station door at 0, 90, 180, 270 degrees (forced, from far away). Turf identity through make, undock, flight, dock, undock (refs, vars, contents, area, a list and a datum that hold a turf; the host turf under the ship comes back as the same object); host `locate()` finds the ship turfs in the turned layout; `get_step` across the seam; a mob walks in and out with the same proc order as on the station; `view`/`range`/`oview` both ways, the ship's walls hide what is behind; the fold turns dir, pixel_x/y/w/z, step and bounds; hooks once each; `can_dock` reasons (too far, too turned, too fast, blocked with the blockers, bad port); a dock with its final approach, a cancel, input ignored; host litter under the ship. It cannot run before stage 4 (no dock procs). |
| `od_collide` | OD only, golden by hand: collision (stage 6). A 3x3 ship hits a dense turf wall flat (on_collide once a wall tile: kind, turfs, speed, energy, normal, masses; after_collide dv; bounce at -0.1 v, never in the wall), breaks through breakable tiles (on_collide TRUE: half speed), stops at a dense anchored obj, not at a loose one or with collide_objs off, stops at a docked ship's turfs, swaps velocity with an equal ship (restitution 1), flies through with collide off; mass read-only. The od_grid edge line changed at stage 6: the footprint stops at the edge and bounces (was: pivot held at the edge). |
| `od_dock_time` | OD only: time of `dock()`/`undock()` of a 7x5 and a 40x25 ship with 500 objs on board, at 0 and 90 degrees. Times go to the server log (`TIME`); the golden checks each is under 200 ms. |
| `static_init_files` | /tg/ say, whisper, me, point, examine got no arguments: their VERB_ARG statics (with `__TYPE__`/`__PROC__`) ran before the genesis static that makes GLOB. BYOND runs static initializers with `__TYPE__` or `__PROC__` after all others. Has its own `scene.dme` (genesis file first, as tgstation.dme). |
| `hearers_ears` | /tg/ speech hearers: ears put on turfs by `loc =`, then `hearers()`, in one tick and the next. Passes; kept as a guard. |
| `overlays_list` | Goonstation's UpdateOverlays bookkeeping (index, ref of the entry, Cut by index, length). `mutable_appearance.overlays = null` did not clear, and `= list` made a list that the appearance did not use, so `atom.appearance = ma` put old overlays on the atom; an /image's dir set after new() did not go to dir 0 as an overlay. |
| `walk_to_paths` | Mob AI paths (PARITY-2, PARITY-8): walk_to planned without the walker, so a dense mob walked into obj walls; no step towards an unreachable target; get_step_away into walls and past Max. Positions per tick. |
| `viewers_sight` | viewers()/hearers() with mob.sight (PARITY-6): BLIND, SEE_MOBS/OBJS/TURFS through a wall, SEE_THRU alone, a blind center. |
| `view_sight` | view()/oview() with the center mob's sight (PARITY-6): BLIND empty (container: the container; no map: the mob), SEE_THRU or all three see through walls, SEE_OBJS/SEE_MOBS show invisible objs/mobs, see_invisible 101, usr center; range() ignores see_invisible. Golden needs `ODH_BY_PORT` on slots 3-5. |
| `hitbox_bounds` | TGMC tank hitbox (bound_x/y -32, 96x96, forceMove). Its locs and the turfs that list it ignored bound_x/bound_y: it took the 3x3 north-east of its loc, so it blocked the wrong tiles; bounds() listed it twice. |

A case folder may hold its own `scene.dme` (when the include order matters) and more `.dm` files.

Output and server logs are in `out/regress/<case>/`.

## Client cases

`client.py` checks what the OD client draws and what the mouse does, with no real mouse and no window focus:

    python -I client.py                    # all cases on OD
    python -I client.py screen_layout --golden   # measure the BYOND layout again
    python -I client.py a b --timing       # per case: odh scene phases, sleeps, probe waits; totals at the end

Speed (HARNESS-8): one client for all cases (odh.py scene --reuse: it leaves the old scene server through the probe
and joins the new one). Scene compiles are skipped when the json is newer than the scene's DM files and the
compiler and has the same defines (scene.json.defines). While a case runs, the next case's server starts beside it
(odh.py scene-prestart, from out/scene_plan.json written by each run); it loads its json but runs no DM code
until odh.py scene takes it (server cvar opendream.test_start_file). Not while a SOLO case runs (frame counts,
times, real keys). FRESH_CLIENT cases get a new client. --no-prestart starts each server when its case asks.

| Case | How | Bug |
|---|---|---|
| `screen_layout` | `scenes/screen_layout`: solid-colour screen objects placed like TGMC buildmode and lobby buttons. Each box is found in the screenshot and its place, in tiles from the marker, is compared with `golden/client_screen_layout.json` (BYOND). | `"NORTH-1.5"` was parsed as NORTH-0.5 (cast instead of floor), so the buildmode grid overlapped. |
| `maptext_hover` | `scenes/maptext_hover` through the test probe: pick at five points of the icon, then a hover. | Mouse map used the maptext texture (lobby buttons hovered on the letters only); a map sent no MouseEntered() before its first click. |
| `animations` | `scenes/animations`: TGMC's animation procs, each on an arrow. The probe samples transform, colour, alpha and place of each. | SpinAnimation did not loop (unnamed animate() arguments dropped); vars set just before animate() were not the start; a step back to a known look ran before earlier steps. |
| `ktturn` | `scenes/ktturn`: a KEEP_TOGETHER object with a far overlay, turned 90 degrees. Picks along its bar must find it, across it must not. | The mouse map turned a keep-together group about the centre of its texture, not its main icon: lying TGMC humans could not be clicked. |
| `easing` | `scenes/easing`: one dot for each easing curve and flag. Both engines are filmed (`odh.py film`) and `scenes/easing/measure.py` gives the progress at each tenth of the move; `golden/client_easing.json` is BYOND. | Animations took 1.5 times too long (client tick rate); BACK and JUMP had wrong curves; no flag meant EASE_OUT for all curves. |
| `coldrsc` | `scenes/mobswap` with none of its 16 icon files (430 KB each) in the disk cache; the server delays its packets 50 ms and drops 1 % (`--server-cvar`). All 16 overlays must show within 5 s. | Resource files went on one reliable channel, 64 packets in flight per round trip: 12 s for the 6.9 MB at 50 ms. Now on `opendream.resource_channels` channels: about 2 s. |
| `tguiscale` | `scenes/tguiscale` at UI scale 1 and 1.25 (probe cvar `display.uiScale`, set back to 0 after): the page sets size and pos as TGUI does (CSS px times devicePixelRatio) and reports its CSS size, winget size, and screenLeft/Top times devicePixelRatio. | At 1.25 the popup took the size as UI units: page 375x250 CSS px for 300x200, and screenLeft gave the pos times 1.25. |
| `menuclose` | `scenes/menuclose`: the right-click menu open on a crate, then clicks through the probe's `mouse` (as OS buttons): a left click outside, a right click on a barrel, a right click where nothing is listed, Esc, a verb picked, a left click outside the open verb submenu, a lost window focus. | The menu took every press outside it and did nothing (MouseFilter Stop, set so it gets keys): a left click left it open, a right click elsewhere opened no new menu, and a lost focus left it open. A left click outside now only closes it (Windows menu rule, not recorded on BYOND); a right click elsewhere opens the new menu at once. |
| `browsersc` | `scenes/browsersc`, 50 ms server lag: a page asks for a browse_rsc file made as TGMC makes its spritesheets (fcopy_rsc, then fdel), a file that never comes (8 times), and a file sent just before the ask. | The fcopy_rsc entry was empty, so TGMC's chat stylesheet never came; each ask for a missing file blocked the browser IO thread 100 ms; a file on its way gave 404 at once. |
| `shuttleout` | `scenes/shuttle` (OD only; `shuttle_cases.py`): level 2's grid on level 1's map, a `/datum/od_grid` placed by `place()` (far off the level: `__od_level_place`). Eye on level 1: frame dumps at 0, 90 and 30 degrees, the marks and the crate where the transform puts them (3 px, 2 degrees); picks on the crate and a ship turf at 30; in flight more places than server ticks; far away and back. | New (shuttle grids, stage 2): the renderer drew one grid, unturned. |
| `shuttleboard` | Same scene, the player on the ship: the ship upright and still on screen at each angle, level 1's mark turned; the wall hides the tile behind it; picks on a ship turf and a level 1 turf; no black cells outside the ship within 5 tiles (not checked where the ship is on whole host tiles at a quarter turn: from stage 4 its walls then shade the outside, as when docked). | New (shuttle grids, stage 2): no turned view. Stage 3: the ship's walls cut black host tiles in a zigzag. |
| `shuttlefly` | `scenes/shuttlefly` (OD only): a `/datum/od_grid` flown by `set_input`. A set flight (80 ticks) ends at the pose the file's copy of `GridFlight` gives (0.05 tiles, 0.5 degrees); on board the host beacons are where that pose puts them; the ship over a host obj and mob on plane 5: not drawn, on board and from outside, and picks find the ship; key to first pixel of a turn (printed). | New (shuttle grids, stage 3): host atoms on a higher plane drew over the ship and took its clicks. |
| `shuttledock` | `scenes/shuttledock` (OD only): frame dumps across `dock()` and `undock()` (forced, from the dock pose), from the station and on board, at 0 and 90 degrees: every kept frame is the first one (on board at 90: the first or the first turned 90 degrees about the player, the last turned), the status line left out; out/shuttledock/ keeps the first and last frame of each. A pilot's dock (final approach from 0.15 tiles and 4 degrees off) ends drawn as the forced dock. Docked: each tile round the ship is drawn where the server's `view()` has it and black where not; a pick on a ship floor gives `turf:18,22,1`. | New (shuttle grids, stage 4). Without the client part: 17-21 tiles change from the station at each dock and undock (the ship's walls start to hide space, its corners show), 140-160 tiles on board. |
| `decalflicker` | `scenes/decalflicker`: turned and scaled floor decals, a mob that walks; window 704x704 (map at 2x). 60 frames; each must be the frame before moved by whole pixels (magenta marks give the move). | The map was drawn from the eye's place to a part of a pixel during a glide; turned sprites (TGMC blood and oil) are sampled bilinear, so their edges changed each frame: decals flickered while walking. |
| `relaunch` | `scenes/relaunch`: a page does what tgchat's relaunch button does (location.href = byond://<server>, then .quit), then `.reconnect`; logins are counted. | G16: the first navigation was lost (two in one script task: Chromium keeps the last) and .quit closed the game. Now a navigation to a server goes as an image load, the client joins that server again, and a .quit with it is ignored; .reconnect joins again (it did nothing). |
| `twoclients` | `scenes/emailui` (TGMC's Personal Computer page) with a second client (`odh.py od-client --scene --second`); each player clicks Inbox and Close. | Both clients on one machine used one folder for browse() files and wrote them at once: a client lost its chat page ("already exists"). The page updates for both players pass (a T17 guard). |
| `dblclick` | `scenes/dblclick`: an input() list and a browse() popup, double clicks through the probe's `mouseat` (OS mouse buttons through the input manager). | T21: a double click on an item of an input() list did nothing (BYOND takes it, as OK) and a second click took the selection away. G1: the browser got each press with a click count of 1, so pages (TGUI lists) had no dblclick. |
| `imageloc` | `scenes/imageloc`: images in client.images moved by image.loc (TGMC shuttle landing outline). "walker" must be drawn on many tiles of its row, "late" only on its new tile, "gone" (moved, then taken out) not after 2 s. BYOND shot: `scenes/imageloc/byond_3s.png`. | The client got an image's loc only when it went into client.images: moves were never drawn and a removal after a move left it on the map. |
| `transit` | `scenes/parallax` with `transit_static.dme`: the KEEP_TOGETHER parallax layer moved 480 px north by its transform, as TGMC's shuttle transit does. The space part of the shot must have no white (white space turfs show where no layer is drawn). | The keep-together texture held only the part of the group that was on the screen before the transform's move: in transit most of the space had no stars. |
| `firesmoke` | `scenes/firesmoke`: /tg/'s burning smoke (`/particles/smoke/burning` and `/small`) on shared particle holders in two crates' vis_contents. After 2 s the probe's `particles` command gives each system's live particles; their mean height must be 10 px or more. | G3: `gravity = list(0, 0.95)` (a list of 2) was dropped, as OD took only lists of 3: no gravity, the smoke stayed in a heap on the burning object (0.4 and 1.3 px; now 18 and 15 px; BYOND rises about a tile). |
| `pixelparallel` | `scenes/projectile -D CHAIN`: in one tick a parallel animate() of pixel_x and one of pixel_y (both with ANIMATION_CONTINUE). The dot must be seen between both ends of x and y at once. | pixel_x and pixel_y were one animated var: the pixel_y step took pixel_x to its end at once (BYOND moves both). |
| `projectile` | `scenes/projectile`: /tg/'s projectile flight (animate_movement NO_STEPS, a tile step and pixel_x/y set back a tile, then animate() with PARALLEL and CONTINUE), two bullets at a time, 20 fps. The probe follows each bullet 2 s; each must stay within 4 px of its line. `measure.py` reads the same from a film of either engine (BYOND: 1 px). | G12: OD had no animate_movement and glided every step, so a bullet was drawn up to a tile behind on one axis and zigzagged 30-40 px off its line. |
| `blurplane` | `scenes/blurplane`: a blur filter (sizes 0.6, 1.8, 2, 3, 5) on render plates set up as TGMC's game plate, over white and black tiles. The 10%-90% width of each edge (map px) and the white and black levels are compared with `golden/client_blurplane.json` (BYOND). | T11: OD's blur was a box of 2 * size + 1 px, not BYOND's Gaussian (sigma = size); a size that is not a whole number lost alpha, so TGMC's eye blur (pain) made the view 25 % darker. |
| `agentswap` | `scenes/mobswap` (agent.txt), 50 ms lag, no preload, o16.dmi not on disk: a new body on the old mob's tile (body icon made at runtime) gets the key and the old mob is deleted in the same tick. The probe's framewatch counts frames after the eye change with no mob drawn (the new body, or the old one held: `held`). | T30: TGMC's spatial agent. The ghost went at once and the new body's look came later (TGMC at 50 ms lag: 5 frames; here 183 frames, 0.8 s): no mob drawn. The old mob now stays drawn until the new one can be (at most opendream.icon_wait). |
| `badscreenloc` | `scenes/badscreenloc`: screen objects at "2,2", "MAP_PREVIEW_0;1,1" (Goonstation's character preview), "foo;bar" and "nomap:4,4"; the probe's screen dump must hold only the "2,2" one (BYOND shot: `scenes/badscreenloc/byond.png`). | OD drew a screen_loc it could not read at 1,1 (a doll in the corner of the Goonstation map) and logged "Invalid offset" for each. |
| `outlinelag` | `scenes/outlinelag`, server lag 150 ms: 28 images in client.images follow a mob that steps each tick (image.loc), as TGMC's TAD landing outline follows the eye. The probe's `track ghost MS img` gives each frame the eye's x and the images' mean x; the gap must stay within 2 tiles of the gap at rest. | T48: each image change was its own reliable message (1100 a second), 64 may wait for an ack: over a 150 ms link the outline fell 25 tiles behind. Now one message for each client each tick. |
| `viewsight` | `scenes/viewsight`: view()/oview()/range() with a client center (eye on the mob, on an obj with MOB_ and EYE_PERSPECTIVE), usr as center, mob.sight 0/BLIND/SEE_THRU. Lines must equal `golden/client_viewsight.txt` (BYOND, `odh.py scene viewsight --by-only --by-port N`). | PARITY-6: view(N, client) threw "Invalid argument"; sight was ignored. |
| `hiddenbrowser` | `scenes/hiddenbrowser`: a chat page loaded into a browser on a pane not shown (TGMC's output_browser), which then shows it; the page reports its size and whether its scroll box has a scrollbar at load and 1 s later (`jsreplies`). | T19: the hidden browser was 1x1 px, so tgchat's first render could find no scrollbar and took window as its scroll box: no autoscroll (a TGMC client: scrollTop 0 after 1000 lines). Now a browser that was never laid out gets its skin size when a page comes. |
| `bugreport` | `scenes/bugreport` (Any macros, a plane master, a screen object, an output control, world.name with "é & #"): `.bugreport TITLE` through the probe with `opendream.bug_report_test` (url.txt in place of the browser, no folder window, no clipboard) writes screenshot.png of the window's size, state.txt (commit, mob at 5,8,1, planes, screen objects) and a URL under 6000 chars for the right repo with a body that decodes; no user or machine name, drive path or IP in them. Then in 10 s: the server's `winset(command=.bugreport)` is refused, Ctrl+Shift+F12 (`keycombo`) and the title bar entry (`sysmenu_select`) reach the report and are held back; a game macro on Ctrl+Shift+F12 wins. | MISC-17: in-game bug report tool (new). |

The test probe (`../probe.py`, `OpenDreamClient/Interface/TestProbeHook.cs`) is on when the client has
`--cvar opendream.test_probe_dir=<name>`. `screen` dumps every sprite of a frame with its rect, `pick x y`
gives the atom under a point, `hover x y` does the same mouse move a real cursor does. `mouse x y left|right`
sends a button press and release through the input manager at a set place (engine `IInputManager.TestMousePosition`),
so open menus and other modals see it first; `press`, `release` and `context` go to the map directly.
`window_focus true|false` sends the main window a focus change as the OS does (engine `IClyde.TestWindowFocus`).
`keycombo F12 ctrl shift` sends the modifiers down, the key down and up, the modifiers up through the input manager
(`handled`: a first-chance handler took the key). `sysmenu` lists the main window's title bar menu entries (Windows),
`sysmenu_select TEXT` posts that entry's WM_SYSCOMMAND. `state` is the bug report's state dump; `bugreports` counts
reports made, refused (sent by the server or a page) and held back by the 10 s limit.
`mouse x y left shift` holds shift (or ctrl, alt) for the click. `mouseat TARGET x y left|right [n]` sends n presses
(2 is a double click) the same way at a point of another control: `prompt:<id>` (an input() or alert() window,
ids from the prompt hook's prompts.json), a browse() popup id, `completion` (the command bar's open completion
list), or a skin element id. `completion` gives that list's entries, the highlighted index and each row's middle
y. `Probe.js_eval(control, expr)`
gives a JS expression's value in a browser control's or popup's page (the page answers through byond://odlog).
