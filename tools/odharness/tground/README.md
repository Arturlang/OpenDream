# tground: a /tg/station round on OpenDream (TG-41)

TG-41 (2026-12-10): for a week /tg/ master's master controller failed at each round start on OD ("MC: tick_budget
sync error ... Ticker, null", "RunQueue failed" every 2 s). No harness check started /tg/ with a player who readies
up, so nothing saw it. This check does that.

    python -I tground.py [--game DIR] [--max-dilation PCT] [--timeout SECS] [--keep] [--extra a.dm,b.dm] [--no-cbt]
    python -I ../gate.py --checks tground          # the same as a gate check (opt-in: not in the default set, not in --all)

`--extra`: more probe files of this folder go into the world (odp_preview_probe.dm: TG-52, the map's consoles and
their overlay states that are not in their icon, lines "ODPREV ..." in the server log). `--no-cbt`: compile with no
CBT, as play.cmd did for /tg/ before TG-52 (map editor icons: consoles drew the "" ERROR state).

Set ODH_SLOT and ODH_BACKGROUND=1 as for every harness command. It takes 5-8 minutes: a tg compile (about 2.5 min;
only when the fingerprint changed: compiler build, defines or a DM file) and a tg init (2-4 min).

## What it does
1. Makes out/tground<slot>/world: junctions to the tg copy's folders (data/ too, so the copy's prefs and config
   load), its .dll files copied, and odround.dme = the copy's tgstation.dme + `odround_probe.dm` (this folder).
   Nothing is written to the copy's root. tg writes its logs and saves into the copy's data/.
2. Compiles odround.dme with `-D CBT` when the fingerprint says it is stale (odh.od_fresh).
3. Starts the OD server and a background client (odh.py od-server / od-client on the slot's ports).
4. The probe (world.log lines "ODROUND ..."): it waits for the lobby and the player. Then it calls the procs of the
   lobby's Ready button (lobby_menu.dm "ready_toggle": auto_deadmin_on_ready_or_latejoin(), ready()). ready()
   calls update_ready_report() and SSticker.update_aggregate_ready_report(), which is where TG-41 broke. Then it
   sets SSticker.start_immediately as the admin Start Now verb does, waits for the round to start and for the
   player's living mob, and watches 600 ds (60 s) of game time.
5. Pass rule:
   - no "MC: tick_budget sync error", "MC: RunQueue failed", "MC: CheckQueue failed", "SoftReset", "MC crashed" or
     "MC restarted" line;
   - SSticker.priority equal to initial() in every 1 s sample;
   - Master.iteration advanced by 100 or more;
   - time dilation over the watch no more than --max-dilation (default 50%; 4% measured on a quiet machine);
   - the player spawned as a living mob;
   - every runtime of the round (tg's data/logs/.../round-*/runtime.log, "runtime error:" lines; numbers masked
     to make a cause) matches `known.json`: the "any" entries plus the entries for the copy's git revision. A new
     cause fails. Each entry has a regex and its reason.
   It prints the init time, the runtime count by cause (known / NEW) and "tground: OK|FAIL ...".

Careful: out/tground<slot>/world_<copy>/ holds junctions into the copy. Do not delete it with `rm -rf` or a
recursive delete that follows junctions (it would empty the copy's folders): `cmd /c rmdir <junction>` each one.

## tgboard.py: boarding a flying shuttle (SHUTTLE-12/23)
`python -I tgboard.py [--angles ..] [--motions ..] [--modes ship,world] [--cases ..] [--keep] [--attach] [--debug]`
with `tgboard_probe.dm`: the mining shuttle flies over clear space, airlock open; the real client walks in and out,
taps, floats in, steps off and back, holds the hull by a mouse click, crawls round its corner, boards from the hold,
lets go, docks with a holder; at each angle, still / drifting / turning, Ship up and World up. Server trace per tick
and the client's film per case; results in out/tgboard<slot>/ (table, results.json, metrics, films/). 326 cases of
2.8-4.7 s (2026-12-12): about 20 min, plus the round start (under 1 min with the compile cached; a cold compile and
init 5-7 min); a filter (one angle, one motion, a few cases) is a 2-3 minute check. See the script's header.

Time (../README.md "Time rules"): all cases of a run share one round. `--budget MIN` runs the most useful cases that
fit MIN minutes with the round start (measured, kept in out/tgboard<slot>/sweep_state.json): the cases that failed
last time first, then cases never run, then the rest, spread over cases, angles and motions. A sweep that needs more
than the time left on the cap is cut the same way by itself. Each case done goes into the state file; `--resume`
(same arguments) runs only the cases not done yet, and the table covers all parts. A part that leaves cases prints
`tgboard: PARTIAL k/n cases done ... next part: ... --resume` and exits 3. With `--keep` the round stays up and the
next part adds `--attach` (no round start); the last part goes without `--keep`. Before each case the run checks
that the case and the stop fit in the time left; else it stops there.

`tgdrift.py` films are one go of the round's probe, so it cannot be cut into parts: `--budget MIN` refuses to start
when the last run's time (out/tgdrift<slot>/run_state.json) does not fit; the cap ends the watch early with the
films got so far.

## shiplight.py: a shuttle launched from a lower deck
`python -I shiplight.py --game DIR --map CONFIG.json [--keep]` with `shiplight_probe.dm`: on a stacked map (a
NebulaStation map config) a mining shuttle on the lower deck is launched by hand; the share of bright map pixels on board
in flight must stay over 0.7 of the docked one. Without the game's `take_host_planes()` it is black (5.6 % docked, 1.2 %
in flight). 4-6 minutes. The probe's command loop (list at its top) also serves other drivers with `--keep`.

## tgmemory.py: the admin memory windows
`python -I tgmemory.py --game DIR [--keep]` with `memory_probe.dm` (DIR needs `code/modules/admin/od_memory`): times the
od_memory procs in a running round, checks that the counts by type add up to all objects, tries a verb as a player with no
rights, prints the top rows of List Holders and List Makers, then opens each window as an admin. Pictures,
`memory.log` and the server log go to out/tgmemory<slot>/. About 4 minutes with the compile cached. The windows alone, in a small world: client case `memtools`.

## The tg copy
Default: E:/GithubRepos/_agent-copies/tg-mcqueue (env TGROUND_GAME or --game for another). Never the user's own
checkout (E:/GithubRepos/tgstation): they play from it, and the check refuses it.

The default copy has the user's data/ and cfg/ (player_saves with their character and job preferences). It stays
on this PC: it is outside the repositories; commit nothing from it.

A copy from a clean tg clone (default preferences: the player is an Assistant through the overflow role):

    git clone https://github.com/tgstation/tgstation <dir>      (or git clone --shared <a local tg clone> <dir>)
    copy rust_g64.dll and navmap_pathfinder64.dll (64-bit builds) into <dir>
    build tgui once (tgui-build.cmd in bin/, or copy tgui/public/*.bundle.* from a built copy)

Nothing else is needed: config/ is in the repository; with no data/next_map.json tg loads its default map. Tested
2026-12-10 with such a copy (E:/GithubRepos/_agent-copies/tg-roundclean): see the TG-41 issue file.

## Failing-first (2026-12-10)
With the TG-41 compiler fix (main a7303e1c) reverted: FAIL (the MC error lines, SSticker.priority null).
With it: OK (tg 64baa8f4795, init 150 s, 0 runtimes, dilation 4%, 1136 MC iterations).

## tgvision_probe.dm: a command loop for sight and camera checks (MISC-60)
An extra probe file (`--extra tgvision_probe.dm`, or `tground.make_work(game, extra=("tgvision_probe.dm",))` from a
driver). After the spawn it reads `<id> <command> <args>` from odv_cmd.txt in the world folder and logs "ODV done <id>
..." lines: goto X Y Z, openspace (open space with a floor beside it), window (a full-tile window beside a wall),
launch (the first shuttle that flies by hand, collide off, over clear space), pose ANGLE, turn DEG, board, where (the
player's world place and its od_shuttle_camera pick). The player has godmode and needs no air. A driver takes frames
with the client probe meanwhile. Used for the multi-z hole, old and new client frames and the World up key test.

`tghall.py [--spots N] [--area TEXT] [--keep] [--attach]`: pictures of station hallways by their fire alarms with engine
lighting on (tg look, Cast shadows, Cast shadows with Walls fade; the area's lights on and off) and the GPU and map time a
frame. The map is the game copy's `data/next_map.json` (a copy of `_maps/map_jsons/<map>.json`; remove it after).
