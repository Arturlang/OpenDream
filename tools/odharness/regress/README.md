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
| `od_dock_time` | OD only: time of `dock()`/`undock()` of a 7x5 and a 40x25 ship with 500 objs on board, at 0 and 90 degrees. Times go to the server log (`TIME`); the golden checks each is under 200 ms. |

Output and server logs are in `out/regress/<case>/`.

## Client cases

`client.py` checks what the OD client draws and what the mouse does, with no real mouse and no window focus:

    python -I client.py                    # all cases on OD, about 35 s
    python -I client.py screen_layout --golden   # measure the BYOND layout again

| Case | How | Bug |
|---|---|---|
| `screen_layout` | `scenes/screen_layout`: solid-colour screen objects placed like TGMC buildmode and lobby buttons. Each box is found in the screenshot and its place, in tiles from the marker, is compared with `golden/client_screen_layout.json` (BYOND). | `"NORTH-1.5"` was parsed as NORTH-0.5 (cast instead of floor), so the buildmode grid overlapped. |
| `maptext_hover` | `scenes/maptext_hover` through the test probe: pick at five points of the icon, then a hover. | Mouse map used the maptext texture (lobby buttons hovered on the letters only); a map sent no MouseEntered() before its first click. |
| `animations` | `scenes/animations`: TGMC's animation procs, each on an arrow. The probe samples transform, colour, alpha and place of each. | SpinAnimation did not loop (unnamed animate() arguments dropped); vars set just before animate() were not the start; a step back to a known look ran before earlier steps. |
| `ktturn` | `scenes/ktturn`: a KEEP_TOGETHER object with a far overlay, turned 90 degrees. Picks along its bar must find it, across it must not. | The mouse map turned a keep-together group about the centre of its texture, not its main icon: lying TGMC humans could not be clicked. |
| `easing` | `scenes/easing`: one dot for each easing curve and flag. Both engines are filmed (`odh.py film`) and `scenes/easing/measure.py` gives the progress at each tenth of the move; `golden/client_easing.json` is BYOND. | Animations took 1.5 times too long (client tick rate); BACK and JUMP had wrong curves; no flag meant EASE_OUT for all curves. |
| `coldrsc` | `scenes/mobswap` with none of its 16 icon files (430 KB each) in the disk cache; the server delays its packets 50 ms and drops 1 % (`--server-cvar`). All 16 overlays must show within 5 s. | Resource files went on one reliable channel, 64 packets in flight per round trip: 12 s for the 6.9 MB at 50 ms. Now on `opendream.resource_channels` channels: about 2 s. |
| `tguiscale` | `scenes/tguiscale` at UI scale 1 and 1.25 (probe cvar `display.uiScale`, set back to 0 after): the page sets size and pos as TGUI does (CSS px times devicePixelRatio) and reports its CSS size, winget size, and screenLeft/Top times devicePixelRatio. | At 1.25 the popup took the size as UI units: page 375x250 CSS px for 300x200, and screenLeft gave the pos times 1.25. |
| `browsersc` | `scenes/browsersc`, 50 ms server lag: a page asks for a browse_rsc file made as TGMC makes its spritesheets (fcopy_rsc, then fdel), a file that never comes (8 times), and a file sent just before the ask. | The fcopy_rsc entry was empty, so TGMC's chat stylesheet never came; each ask for a missing file blocked the browser IO thread 100 ms; a file on its way gave 404 at once. |
| `shuttleout` | `scenes/shuttle` (OD only; `shuttle_cases.py`): level 2's grid on level 1's map, a `/datum/od_grid` placed by `place()` (far off the level: `__od_level_place`). Eye on level 1: frame dumps at 0, 90 and 30 degrees, the marks and the crate where the transform puts them (3 px, 2 degrees); picks on the crate and a ship turf at 30; in flight more places than server ticks; far away and back. | New (shuttle grids, stage 2): the renderer drew one grid, unturned. |
| `shuttleboard` | Same scene, the player on the ship: the ship upright and still on screen at each angle, level 1's mark turned; the wall hides the tile behind it; picks on a ship turf and a level 1 turf; no black cells outside the ship within 5 tiles (not checked where the ship is on whole host tiles at a quarter turn: from stage 4 its walls then shade the outside, as when docked). | New (shuttle grids, stage 2): no turned view. Stage 3: the ship's walls cut black host tiles in a zigzag. |
| `shuttlefly` | `scenes/shuttlefly` (OD only): a `/datum/od_grid` flown by `set_input`. A set flight (80 ticks) ends at the pose the file's copy of `GridFlight` gives (0.05 tiles, 0.5 degrees); on board the host beacons are where that pose puts them; the ship over a host obj and mob on plane 5: not drawn, on board and from outside, and picks find the ship; key to first pixel of a turn (printed). | New (shuttle grids, stage 3): host atoms on a higher plane drew over the ship and took its clicks. |
| `shuttledock` | `scenes/shuttledock` (OD only): frame dumps across `dock()` and `undock()` (forced, from the dock pose), from the station and on board, at 0 and 90 degrees: every kept frame is the first one (on board at 90: the first or the first turned 90 degrees about the player, the last turned), the status line left out; out/shuttledock/ keeps the first and last frame of each. A pilot's dock (final approach from 0.15 tiles and 4 degrees off) ends drawn as the forced dock. Docked: each tile round the ship is drawn where the server's `view()` has it and black where not; a pick on a ship floor gives `turf:18,22,1`. | New (shuttle grids, stage 4). Without the client part: 17-21 tiles change from the station at each dock and undock (the ship's walls start to hide space, its corners show), 140-160 tiles on board. |

The test probe (`../probe.py`, `OpenDreamClient/Interface/TestProbeHook.cs`) is on when the client has
`--cvar opendream.test_probe_dir=<name>`. `screen` dumps every sprite of a frame with its rect, `pick x y`
gives the atom under a point, `hover x y` does the same mouse move a real cursor does.
