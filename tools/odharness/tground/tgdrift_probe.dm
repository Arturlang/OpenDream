// tgdrift probe (PHYS-2, tgdrift.py): with tground's round start, after the spawn. In a clear part of space on the
// player's level it makes a 10-tile plating strip with gravity (forced_gravity) and a wall 10 tiles past its end. Each
// film (client.fps 20, 60, 240): the player walks east along the strip (the plain walk), steps off into space (tg's
// drift, force 1), stops with the wall in reach, pushes off it west (a key step, then the drift), lands on the strip
// (gravity: stops where it is) and walks west on it. Keys as SSinput's keyLoop: client.Move() each tick while held.
// Lines "ODDRIFT ..." in world.log; tgdrift.py films the client (probe track eye) and reads them.

#ifdef OPENDREAM_SPACE_DRIFT
#define OD_SPACE_DRIFT_ON 1
#define OD_ENGINE_DRIFT(A) (!!A.drift_handler?.od_engine)
#else
#define OD_SPACE_DRIFT_ON 0
#define OD_ENGINE_DRIFT(A) 0
#endif

/datum/odround_extra/drift
	/// Real client clicks asked of tgdrift.py (--only-pt3)
	var/pt3_clicks = 0
	/// Whether the throw's callback was called, which also has to happen if a teleport cuts the throw short
	var/pt3_throw_ended = FALSE
	var/x0
	var/y0
	var/z0

/datum/odround_extra/drift/proc/log_line(text)
	world.log << "ODDRIFT [text]"

/// A 34 x 7 block of plain space with nothing in it, away from the map's edges
/datum/odround_extra/drift/proc/find_space(z)
	for(var/y in 30 to world.maxy - 40 step 9)
		for(var/x in 30 to world.maxx - 70 step 11)
			var/clear = TRUE
			for(var/turf/T as anything in block(locate(x, y, z), locate(x + 33, y + 6, z)))
				if(!isspaceturf(T) || length(T.contents))
					clear = FALSE
					break
			if(clear)
				x0 = x
				y0 = y + 3
				z0 = z
				return TRUE
	return FALSE

/// Holds a movement key for the time given (deciseconds), as SSinput's keyLoop
/datum/odround_extra/drift/proc/hold(client/C, dir, time, off_x = 0)
	var/until = world.time + time
	while(world.time < until && C?.mob)
		C.Move(get_step(C.mob, dir), dir)
		sleep(world.tick_lag)
		// Held till the step off the strip's end (a slow mob takes longer)
		if(off_x && C.mob.x >= off_x)
			break

/// Holds a key as a player does: SSinput's keyLoop moves the mob each tick (and sees the key let go)
/datum/odround_extra/drift/proc/press(client/C, dir, time, until_x = 0, sign = 1)
	var/until = world.time + time
	C.intended_direction = dir
	while(world.time < until && C?.mob)
		sleep(world.tick_lag)
		if(until_x && (C.mob.x - until_x) * sign >= 0)
			break
	C.intended_direction = NONE

/// Place of M in tiles (x) with its offset between tiles
/datum/odround_extra/drift/proc/px(mob/M)
	var/list/i = od_drift_info(M)
	return M.x + (i ? i[3] : 0)

/datum/odround_extra/drift/proc/wait_still(mob/M, time)
	var/until = world.time + time
	while(world.time < until && M.drift_handler)
		sleep(world.tick_lag)

/datum/odround_extra/drift/run(client/C)
	var/mob/living/M = C.mob
	// The station's level: the player may spawn elsewhere (arrivals)
	var/list/station = SSmapping.levels_by_trait(ZTRAIT_STATION)
	var/z = length(station) ? station[1] : M.z
	if(!find_space(z))
		log_line("FAIL no clear space on z [z]")
		return
	for(var/x in x0 + 1 to x0 + 10)
		var/turf/T = locate(x, y0, z0)
		T = T?.ChangeTurf(/turf/open/floor/plating/airless)
		if(!T)
			log_line("FAIL no plating at [x],[y0],[z0] (maxx [world.maxx])")
			return
		T.AddElement(/datum/element/forced_gravity, 1)
	var/turf/wall = locate(x0 + 21, y0, z0)
	wall.ChangeTurf(/turf/closed/wall/r_wall)
	ADD_TRAIT(M, TRAIT_GODMODE, "tgdrift")
	ADD_TRAIT(M, TRAIT_RESISTLOWPRESSURE, "tgdrift")
	ADD_TRAIT(M, TRAIT_RESISTCOLD, "tgdrift")
	ADD_TRAIT(M, TRAIT_NOBREATH, "tgdrift")
	log_line("area x0=[x0] y=[y0] z=[z0] floor [x0 + 1]-[x0 + 10] wall [x0 + 21] define=[OD_SPACE_DRIFT_ON]")
	var/only = fexists("tgdrift_only.txt") ? file2text("tgdrift_only.txt") : ""
	// tgdrift.py --only-slide: only the slide film (PHYS-3), after tg's spawn freeze
	if(only == "slide" || only == "diagonal" || only == "gwalk" || only == "pt3" || only == "pt3dash" || only == "zgwall" || only == "lag" || only == "wall lag" || only == "close")
		M.set_move_intent(MOVE_INTENT_RUN)
		var/t_wait = world.time
		while(world.time < t_wait + 200 && (HAS_TRAIT(M, TRAIT_NO_TRANSFORM) || !(M.mobility_flags & MOBILITY_MOVE)))
			sleep(world.tick_lag)
		if(only == "slide")
			__odround_zg_pick(C, TRUE)
			run_slidefilm(C, M)
		else if(only == "pt3dash")
			run_pt3_dash(C, M)
		else if(only == "zgwall" || only == "wall lag")
			run_zgwall(C, M)
			if(only == "wall lag")
				run_lagfilm(C, M)
		else if(only == "close")
			run_zgclose(C, M)
		else if(only == "lag")
			run_lagfilm(C, M)
		else if(only == "pt3")
			run_pt3(C, M)
		else if(only == "gwalk")
			run_gwalkfilm(C, M)
		else
			run_diagfilm(C, M)
		log_line("DONE")
		return
	// The menu pick, then on for every film: they test the walk
	run_zgpick(C, M)
	if(only == "diag")
		run_zgdiag(C, M)
		log_line("DONE")
		return
	// tgdrift.py --only-zg N: only the zero-g films, N rounds of them in this one /tg/ round
	if(findtext(only, "zg") == 1)
		run_tapfilm(C, M)
		run_slidefilm(C, M)
		for(var/n in 1 to max(1, text2num(copytext(only, 4)) || 1))
			run_zerog(C, M)
		log_line("DONE")
		return
	for(var/fps in list(20, 60, 240))
		M.forceMove(locate(x0 + 2, y0, z0))
		C.fps = fps
		sleep(10)
		log_line("film fps=[fps] walk_delay=[M.cached_multiplicative_slowdown] t=[world.time]")
		var/t0 = world.time
		sleep(20) // tgdrift.py starts the film
		hold(C, EAST, 80, x0 + 11) // Along the strip and off its end
		log_line("off x=[M.x] drifting=[!!M.drift_handler] t=[world.time]")
		wait_still(M, 120)
		log_line("stopped x=[M.x] info=[json_encode(od_drift_info(M))] t=[world.time]")
		sleep(5)
		hold(C, WEST, 2) // Push off the wall
		log_line("pushed x=[M.x] drifting=[!!M.drift_handler] t=[world.time]")
		wait_still(M, 120)
		log_line("landed x=[M.x] info=[json_encode(od_drift_info(M))] t=[world.time]")
		hold(C, WEST, 10)
		log_line("walked x=[M.x] t=[world.time]")
		sleep(max(0, t0 + 200 - world.time))
	run_zerog(C, M)
	run_tapfilm(C, M)
	run_slidefilm(C, M)
	run_hold(C, M)
	run_items(M)
	log_line("DONE")

/// Zero-g walks (the user: "if you are nograv you should use pixel movement"). A wall row with no gravity beside it
/// and plating with gravity at its east end. Per film: walk east along the wall, let go between tiles (stops where it
/// is), on into gravity and a gravity walk, back west into zero g, along the wall and off its west end (tg's drift),
/// then a jetpack from rest in open space and its drift. Keys as a player: client.intended_direction (keyLoop).
/datum/odround_extra/drift/proc/run_zerog(client/C, mob/living/carbon/human/M)
	var/yz = y0 - 2
	for(var/x in x0 + 6 to x0 + 14)
		var/turf/T = locate(x, y0 - 3, z0)
		T.ChangeTurf(/turf/closed/wall/r_wall)
	for(var/x in x0 + 16 to x0 + 19)
		var/turf/T = locate(x, yz, z0)
		T = T.ChangeTurf(/turf/open/floor/plating/airless)
		T.AddElement(/datum/element/forced_gravity, 1)
	log_line("zg area y=[yz] wall [x0 + 6]-[x0 + 14] gravity [x0 + 16]-[x0 + 19]")
	for(var/fps in list(20, 60, 240))
		M.forceMove(locate(x0 + 8, yz, z0))
		C.fps = fps
		sleep(10)
		log_line("zgfilm fps=[fps] walk_delay=[M.cached_multiplicative_slowdown] t=[world.time]")
		var/t0 = world.time
		sleep(20)
		press(C, EAST, 5)
		var/list/info = od_drift_info(M)
		log_line("zg walking x=[M.x] info=[json_encode(info)]")
		if(!info || !info[1])
			log_line("FAIL zero-g walk along a wall is not a drift body (tile steps)")
		press(C, EAST, 30, x0 + 11)
		sleep(10)
		info = od_drift_info(M)
		log_line("zstop x=[M.x] info=[json_encode(info)]")
		if(!info || abs(info[3]) < 0.05)
			log_line("FAIL zero-g walk let go did not stop between tiles")
		press(C, EAST, 60, x0 + 18)
		log_line("zg gravity x=[M.x] info=[json_encode(od_drift_info(M))]")
		press(C, WEST, 60, x0 + 12, -1)
		press(C, WEST, 80, x0 + 4, -1)
		log_line("zg off x=[M.x] drifting=[!!M.drift_handler] info=[json_encode(od_drift_info(M))]")
		var/until = world.time + 60
		while(world.time < until && M.drift_handler && M.x > x0 + 2)
			sleep(world.tick_lag)
		qdel(M.drift_handler)
		sleep(4)
		log_line("zstop x=[M.x] info=[json_encode(od_drift_info(M))]")
		// Jetpack from rest in open space: keys move it, let go: it drifts on
		var/obj/item/tank/jetpack/J = new(M.loc)
		if(M.back)
			M.dropItemToGround(M.back, force = TRUE)
		M.equip_to_slot_if_possible(J, ITEM_SLOT_BACK, disable_warning = TRUE)
		J.turn_on(M)
		sleep(5)
		press(C, EAST, 15)
		log_line("zg jet x=[M.x] info=[json_encode(od_drift_info(M))]")
		GLOB_tgdrift_watch = M
		sleep(15)
		GLOB_tgdrift_watch = null
		qdel(M.drift_handler)
		sleep(4)
		log_line("zstop x=[M.x] info=[json_encode(od_drift_info(M))]")
		J.turn_off(M)
		qdel(J)
		sleep(max(0, t0 + 300 - world.time))

/// Holds a key `ticks` ticks through keyLoop beside the zero-g wall; list(walk seen, body seen, tiles entered, least
/// ticks between tile changes, rest offset along x, x moved). switch_at: at that tick the pick goes off (no wait).
/datum/odround_extra/drift/proc/zgpick_press(client/C, mob/living/carbon/human/M, ticks, switch_at = 0)
	var/walk = 0
	var/body = 0
	var/steps = 0
	var/gap = 1000
	var/last_step = 0
	var/turf/last_loc = M.loc
	var/x_start = px(M)
	// Per tick: place, ticks to the client's next move, drift handler
	var/input_fired = SSinput.times_fired
	var/list/trace = list("t0=[world.time] md=[(C.move_delay - world.time) / world.tick_lag] keyloop=[(M in GLOB.keyloop_list)] focus=[M.focus == M] mobility=[!!(M.mobility_flags & MOBILITY_MOVE)] notransform=[HAS_TRAIT(M, TRAIT_NO_TRANSFORM)] stat=[M.stat] input_can_fire=[SSinput.can_fire] input_init=[SSinput.initialized]")
	C.intended_direction = EAST
	for(var/i in 1 to ticks + 8)
		if(i == switch_at)
			winset(C, "opendream_zerogwalk", "is-checked=false")
		sleep(world.tick_lag)
		trace += "[i]:[round(px(M) - x_start, 0.01)]/[round((C.move_delay - world.time) / world.tick_lag, 0.1)][M.drift_handler ? "d" : ""][i < ticks && C.intended_direction != EAST ? "!key=[C.intended_direction]" : ""]"
		if(i == ticks)
			C.intended_direction = NONE
#ifdef OPENDREAM_SPACE_DRIFT
		walk |= !!M.od_zg_key
#endif
		var/list/info = od_drift_info(M)
		if(info && (info[1] || info[2]))
			body = 1
		if(M.loc != last_loc)
			if(steps)
				gap = min(gap, i - last_step)
			steps++
			last_step = i
			last_loc = M.loc
	C.intended_direction = NONE
	var/list/info = od_drift_info(M)
	trace += "input_fired=[SSinput.times_fired - input_fired]"
	log_line("zgpick trace [jointext(trace, " ")]")
	return list(walk, body, steps, gap, info ? info[3] : 0, px(M) - x_start)

/// On T's centre with no drift: a move onto the same turf keeps a rest offset, so in from the turf beside it
/datum/odround_extra/drift/proc/to_centre(mob/M, turf/T)
	QDEL_NULL(M.drift_handler)
	M.forceMove(get_step(T, NORTH))
	M.forceMove(T)

/// The menu pick "Zero-g pixel movement": off by default: a zero-g key beside a wall takes tg's tile steps (no place
/// between tile centres at rest, tg's move delay between steps); on: the engine's walk; switched off in a walk: the
/// walk lets go and tile steps go on. Leaves the pick on.
/datum/odround_extra/drift/proc/run_zgpick(client/C, mob/living/carbon/human/M)
	var/yz = y0 - 2
	for(var/x in x0 + 6 to x0 + 14)
		var/turf/T = locate(x, y0 - 3, z0)
		T.ChangeTurf(/turf/closed/wall/r_wall)
	// A player's usual pace (the spawned character's prefs may walk)
	M.set_move_intent(MOVE_INTENT_RUN)
	// tg holds round-start mobs (TRAIT_NO_TRANSFORM) for 3 s of real time: client/Move refuses till then. A fixed
	// sleep of game time was too short on a slow server (one step of four, or none). --zgpick-early: no wait
	var/only = fexists("tgdrift_only.txt") ? file2text("tgdrift_only.txt") : ""
	var/t_wait = world.time
	while(!findtext(only, "early") && world.time < t_wait + 200 && (HAS_TRAIT(M, TRAIT_NO_TRANSFORM) || !(M.mobility_flags & MOBILITY_MOVE)))
		sleep(world.tick_lag)
	log_line("zgpick free to move after [world.time - t_wait] ds: no_transform=[HAS_TRAIT(M, TRAIT_NO_TRANSFORM)]")
	var/delay_ticks = M.cached_multiplicative_slowdown / world.tick_lag
	// The default, with no pick made (a fresh client config)
	to_centre(M, locate(x0 + 7, yz, z0))
	sleep(4)
	var/list/r = zgpick_press(C, M, 12)
	log_line("zgpick default walk=[r[1]] body=[r[2]] tiles=[r[3]] least_gap=[r[4]] ticks (delay [delay_ticks]) rest=[r[5]] moved=[r[6]]")
	if(r[1] || r[2])
		log_line("FAIL zgpick: the zero-g walk ran with the pick off (the default)")
	if(r[3] < 2 || r[4] < delay_ticks - 0.5 || abs(r[5]) > 0.02 || abs(r[6] - round(r[6])) > 0.02)
		log_line("FAIL zgpick: pick off: not tg's whole tile steps at its move delay")
	if(!__odround_zg_pick(C, TRUE))
		log_line("FAIL zgpick: the pick was not read by the server")
		return
	to_centre(M, locate(x0 + 7, yz, z0))
	sleep(4)
	r = zgpick_press(C, M, 5)
	log_line("zgpick on walk=[r[1]] body=[r[2]] tiles=[r[3]] rest=[r[5]] moved=[r[6]]")
	if(!r[1] || !r[2])
		log_line("FAIL zgpick: pick on: no zero-g walk")
	run_zgfine(C, M)
	// A tap from a tile with only a diagonal wall: the run-on enters a tile with nothing to hold: tg's drift from there.
	// 3 key ticks: with the speed-up (PHYS-3) a shorter tap stays in its tile, where the wall is still in reach
	to_centre(M, locate(x0 + 15, yz, z0))
	sleep(4)
	r = zgpick_press(C, M, 3)
	var/tap_drift = !!M.drift_handler
	log_line("zgpick diagonal tap: tiles=[r[3]] moved=[r[6]] x=[M.x] drifting=[tap_drift]")
	if(r[3] < 1 || !tap_drift)
		log_line("FAIL zgpick: a tap off a diagonal hold rests with nothing to hold (tg drifts)")
	// Switched off while walking: the walk lets go, tg's tile steps go on, it ends on a tile centre
	to_centre(M, locate(x0 + 7, yz, z0))
	sleep(4)
	r = zgpick_press(C, M, 14, 3)
	var/still_walking = 0
#ifdef OPENDREAM_SPACE_DRIFT
	still_walking = M.od_zg_key
#endif
	log_line("zgpick switched off in a walk: walk=[r[1]] tiles=[r[3]] rest=[r[5]] moved=[r[6]] read=[od_zerog_walk(C)] still_walking=[still_walking]")
	if(od_zerog_walk(C) || still_walking || r[3] < 2 || abs(r[5]) > 0.02)
		log_line("FAIL zgpick: switched off in a walk: not let go into tile steps")
	if(!__odround_zg_pick(C, TRUE))
		log_line("FAIL zgpick: the pick was not read by the server")

/// PHYS-3, the user: "any kind of moving still forces you to be tile-based, including jetpack". With the pick on: a
/// short tap moves less than a tile and rests between tiles (beside a wall, with a jetpack); a sideways offset stays
/// in a walk with nothing beside it; a walk with no key change rests at more than the 1/3 tile lattice of one key tick.
/datum/odround_extra/drift/proc/run_zgfine(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	var/yz = y0 - 2
	var/list/taps = list()
	for(var/ticks in list(1, 2, 3))
		var/list/r = zgfine_tap(C, M, locate(x0 + 7, yz, z0), list(EAST), list(ticks))
		taps += r[1]
	log_line("zgfine wall taps 1/2/3 key ticks moved [jointext(taps, " ")] tiles")
	if(taps[1] > 0.5)
		log_line("FAIL zgfine: a 1-tick zero-g tap beside a wall moved [taps[1]] tiles (whole-tile feel)")
	if(abs(taps[2] - taps[1]) < 0.02 || abs(taps[3] - taps[2]) < 0.02)
		log_line("FAIL zgfine: taps of 1, 2, 3 key ticks rest at the same place")
	// Off the row: a tap north, then east with nothing north of it: the offset across stays
	var/list/s = zgfine_tap(C, M, locate(x0 + 7, yz, z0), list(NORTH, EAST), list(1, 6))
	log_line("zgfine sideways tap north then east: rest [s[2]],[s[3]] moved [s[1]]")
	if(abs(s[3]) < 0.05)
		log_line("FAIL zgfine: a walk along open space pulled the offset across back onto the tile row")
	// Jetpack, stabilisers on, open space
	var/obj/item/tank/jetpack/J = new(M.loc)
	if(M.back)
		M.dropItemToGround(M.back, force = TRUE)
	M.equip_to_slot_if_possible(J, ITEM_SLOT_BACK, disable_warning = TRUE)
	J.configure_jetpack(TRUE, M)
	J.turn_on(M)
	var/list/j = zgfine_tap(C, M, locate(x0 + 24, yz, z0), list(EAST), list(1))
	var/list/j2 = zgfine_tap(C, M, locate(x0 + 24, yz, z0), list(EAST, NORTH), list(6, 6))
	J.turn_off(M)
	qdel(J)
	log_line("zgfine jetpack tap moved [j[1]] rest [j[2]],[j[3]]; east then north rest [j2[2]],[j2[3]]")
	if(j[1] > 0.5)
		log_line("FAIL zgfine: a 1-tick jetpack tap moved [j[1]] tiles")
	if(abs(j2[2]) < 0.02 && abs(j2[3]) < 0.02)
		log_line("FAIL zgfine: a jetpack turn rested on a tile centre")
	run_gravfine(C, M)
#endif

/// PHYS-3, the user: "pixel movement under gravity ... can be a separate option". On the strip with gravity: pick off
/// (the default): tg's tile steps; pick on: a tap moves part of a tile, a let go stops where it is (no drift), the end
/// of the strip (space, no gravity, nothing to hold) is tg's drift. Leaves the pick off.
/datum/odround_extra/drift/proc/run_gravfine(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	__odround_grav_pick(C, FALSE)
	var/list/off = zgfine_tap(C, M, locate(x0 + 3, y0, z0), list(EAST), list(1))
	log_line("gravfine pick off tap moved [off[1]] rest [off[2]]")
	if(abs(off[1] - round(off[1])) > 0.02 || abs(off[2]) > 0.02)
		log_line("FAIL gravfine: pick off: not tg's whole tile steps")
	if(!__odround_grav_pick(C, TRUE))
		log_line("FAIL gravfine: the pick was not read by the server")
		return
	var/list/taps = list()
	for(var/ticks in list(1, 2, 3))
		var/list/r = zgfine_tap(C, M, locate(x0 + 3, y0, z0), list(EAST), list(ticks))
		taps += r[1]
	log_line("gravfine pick on taps 1/2/3 key ticks moved [jointext(taps, " ")] tiles")
	// Quicker speed-up than in zero g, so a 1-tick tap goes about half a tile
	if(taps[1] <= 0 || taps[1] >= 0.9 || abs(taps[2] - round(taps[2])) < 0.02)
		log_line("FAIL gravfine: pick on: taps with gravity moved [jointext(taps, " ")] tiles (whole tile steps)")
	// A hold, let go: stops in a short run-on, no tg drift
	to_centre(M, locate(x0 + 2, y0, z0))
	sleep(4)
	C.intended_direction = EAST
	for(var/k in 1 to 6)
		sleep(world.tick_lag)
	var/walked = !!M.od_zg_key
	C.intended_direction = NONE
	sleep(5)
	var/list/info = od_drift_info(M)
	log_line("gravfine hold: walk=[walked] drifting=[!!M.drift_handler] x=[M.x] info=[json_encode(info)]")
	if(!walked || M.drift_handler || (info && (info[1] || info[2])))
		log_line("FAIL gravfine: pick on: a held key with gravity is not a walk that stops on let go")
	__odround_grav_pick(C, FALSE)
	to_centre(M, locate(x0 + 3, y0, z0))
#endif

/// MOVE-27, the user: "sometimes when moving diagonally (switching to diagonal, just moving straight is fine) has a bit
/// of a stutter". A plating floor with gravity, no walls; tg's tile walk (the gravity pixel pick off, as the user plays).
/// Films at client fps 60, 120, 240: keys east, then north-east, east, south-east, east, north, north-east, ...
/// through keyLoop. Lines "ODDRIFT diagstep ..." give the server's tile each tick it changes (time, place, glide).
/datum/odround_extra/drift/proc/run_diagfilm(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	__odround_grav_pick(C, FALSE)
	__odround_zg_pick(C, FALSE)
#endif
	var/list/b = find_block(z0, 32, 12)
	if(!b)
		log_line("FAIL diag: no clear block")
		return
	var/bx = b[1]
	var/by = b[2]
	for(var/turf/T as anything in block(locate(bx, by, z0), locate(bx + 31, by + 11, z0)))
		T = T.ChangeTurf(/turf/open/floor/plating/airless)
		T.AddElement(/datum/element/forced_gravity, 1)
	var/list/keys = list(EAST, NORTHEAST, EAST, SOUTHEAST, EAST, NORTHEAST, NORTH, NORTHEAST, EAST, SOUTHEAST, SOUTH, SOUTHEAST)
	log_line("diag area bx=[bx] by=[by] walk_delay=[M.cached_multiplicative_slowdown] tick=[world.tick_lag]")
	for(var/fps in list(60, 120, 240))
		M.forceMove(locate(bx + 2, by + 5, z0))
		C.fps = fps
		sleep(10)
		log_line("diagfilm fps=[fps] walk_delay=[M.cached_multiplicative_slowdown] t=[world.time]")
		sleep(20) // tgdrift.py starts the film
		var/turf/last = M.loc
		var/list/steps = list()
		for(var/i in 1 to length(keys))
			C.intended_direction = keys[i]
			// Holds of 5, 6, 7 ticks: the switch comes at a different point of the step each time
			for(var/k in 1 to 5 + (i % 3))
				sleep(world.tick_lag)
				if(M.loc != last)
					steps += "[world.time]:[M.x],[M.y]:[M.glide_size]:[keys[i]]"
					last = M.loc
		C.intended_direction = NONE
		sleep(10)
		log_line("diagsteps fps=[fps] [jointext(steps, " ")]")

/// MOVE-28, the user: "did we fix the issue where ... movement stuttered and forces you into the center of a tile too
/// much", "not tile based but pixel movement", "issue is while walking in gravity", "usually stopping". A room with
/// gravity: lane A (open floor, an airlock at its east end), lane B (a wall row above), lane C (a table above and a
/// table ahead), a standing mob beside lane A. Films at 60 fps with the gravity pixel pick on, then the same lane A
/// parts with it off (tg's tile steps, for comparison). Each part: keys through keyLoop, the server's place each tick
/// in a line "ODDRIFT gwalk part=...". Parts start at least 3 tiles from where the last ended (the film is split there).
/datum/odround_extra/drift/proc/run_gwalkfilm(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	var/list/b = find_block(z0, 32, 12)
	if(!b)
		log_line("FAIL gwalk: no clear block")
		return
	var/bx = b[1]
	var/by = b[2]
	for(var/turf/T as anything in block(locate(bx, by, z0), locate(bx + 31, by + 11, z0)))
		T = T.ChangeTurf(/turf/open/floor/plating)
		T.AddElement(/datum/element/forced_gravity, 1)
	var/la = by + 2
	var/lb = by + 5
	var/lc = by + 8
	for(var/x in bx + 2 to bx + 20)
		var/turf/T = locate(x, lb + 1, z0)
		T.ChangeTurf(/turf/closed/wall/r_wall)
	// An airlock in a wall across lane A
	for(var/y in la - 1 to la + 1)
		if(y != la)
			var/turf/T = locate(bx + 26, y, z0)
			T.ChangeTurf(/turf/closed/wall/r_wall)
	new /obj/machinery/door/airlock/public/glass(locate(bx + 26, la, z0))
	new /obj/structure/table(locate(bx + 9, lc + 1, z0))
	new /obj/structure/table(locate(bx + 16, lc, z0))
	var/mob/living/carbon/human/other = new(locate(bx + 12, la - 1, z0))
	other.name = "gwalk dummy"
	__odround_zg_pick(C, TRUE)
	__odround_grav_pick(C, TRUE)
	C.fps = 60
	to_centre(M, locate(bx + 2, la, z0))
	sleep(10)
	log_line("gwalk area bx=[bx] by=[by] speed=[10 / M.cached_multiplicative_slowdown] tick=[world.tick_lag] pick=[od_grav_walk(C)]")
	log_line("gwalkfilm fps=60 walk_delay=[M.cached_multiplicative_slowdown] t=[world.time]")
	sleep(20) // tgdrift.py starts the film
	gwalk_part(C, M, "hold 6 tiles", locate(bx + 2, la, z0), list(EAST), list(18))
	gwalk_part(C, M, "release mid-tile", locate(bx + 2, lb, z0), list(EAST), list(4))
	gwalk_part(C, M, "tap", locate(bx + 2, lc, z0), list(EAST), list(1))
	gwalk_part(C, M, "reverse", locate(bx + 6, la, z0), list(EAST, WEST), list(5, 5))
	gwalk_part(C, M, "along the wall", locate(bx + 3, lb, z0), list(EAST), list(12))
	gwalk_part(C, M, "turn mid-tile", locate(bx + 3, la, z0), list(EAST, SOUTH), list(4, 4))
	gwalk_part(C, M, "diagonal", locate(bx + 3, lc - 1, z0), list(NORTHEAST), list(8))
	gwalk_part(C, M, "diagonal along the wall", locate(bx + 6, lb, z0), list(NORTHEAST), list(10))
	gwalk_part(C, M, "release beside a table", locate(bx + 6, lc, z0), list(EAST), list(7))
	gwalk_part(C, M, "walk into a table", locate(bx + 12, lc, z0), list(EAST), list(9))
	gwalk_part(C, M, "release beside a mob", locate(bx + 8, la, z0), list(EAST), list(10))
	gwalk_part(C, M, "stop at the wall", locate(bx + 14, lb - 2, z0), list(NORTH), list(6))
	gwalk_part(C, M, "through the airlock", locate(bx + 21, la, z0), list(EAST), list(30))
	// At rest a little east of its tile's centre, then a mob / a crate comes into the tile east of it
	gwalk_part(C, M, "mob comes beside", locate(bx + 3, lc, z0), list(EAST), list(4), other, EAST)
	var/obj/structure/closet/crate/crate = new(locate(bx + 30, by + 11, z0))
	gwalk_part(C, M, "crate comes beside", locate(bx + 3, lb, z0), list(EAST), list(4), crate, EAST)
	qdel(crate)
	// The pick off: tg's tile steps (BYOND's walk), the same parts
	__odround_grav_pick(C, FALSE)
	gwalk_part(C, M, "tile: hold 6 tiles", locate(bx + 2, la, z0), list(EAST), list(18))
	gwalk_part(C, M, "tile: release mid-tile", locate(bx + 2, lb, z0), list(EAST), list(4))
	qdel(other)
#endif

#ifdef OPENDREAM_SPACE_DRIFT
/// One part of the gravity walk film: from T's centre, dirs[i] held ticks[i] ticks through keyLoop, then 20 ticks
/// still. The server's place each tick (to 3 decimals) and the tick the key went up.
/datum/odround_extra/drift/proc/gwalk_part(client/C, mob/living/carbon/human/M, name, turf/T, list/dirs, list/ticks, atom/movable/comer, comer_dir)
	to_centre(M, T)
	sleep(6)
	var/list/path = list()
	var/list/keys = list()
	var/up = 0
	for(var/i in 1 to length(dirs))
		C.intended_direction = dirs[i]
		keys += "[dirs[i]]x[ticks[i]]"
		for(var/k in 1 to ticks[i])
			sleep(world.tick_lag)
			var/list/p = place(M)
			path += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
	C.intended_direction = NONE
	up = length(path)
	for(var/k in 1 to 20)
		// 4 ticks after the key is up: something comes into the tile beside it
		if(comer && k == 5)
			comer.forceMove(get_step(M, comer_dir))
		sleep(world.tick_lag)
		var/list/p = place(M)
		path += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
	log_line("gwalk part=[name] keys=[jointext(keys, "+")] up=[up] start=[T.x],[T.y] path=[jointext(path, " ")]")
#endif

/// A clear block of space w x h on level z away from the first area (x0, y0): list(x, y) of its low corner, or null
/datum/odround_extra/drift/proc/find_block(z, w, h)
	for(var/y in 20 to world.maxy - h - 20 step 5)
		for(var/x in 20 to world.maxx - w - 20 step 7)
			if(x <= x0 + 34 && x + w >= x0 - 1 && y <= y0 + 4 && y + h >= y0 - 4)
				continue
			var/clear = TRUE
			for(var/turf/T as anything in block(locate(x, y, z), locate(x + w - 1, y + h - 1, z)))
				if(!isspaceturf(T) || length(T.contents))
					clear = FALSE
					break
			if(clear)
				return list(x, y)
	return null

/// PHYS-3 slide film (60 fps). The user: "going diagonal near walls does not smoothly move you along it, there should
/// be no speedloss", "pixel movement isn't instant in gravity situations, there should be no momentum", "sometimes you
/// bounce into objects ... and then it brings you back". A zero-g lane (wall above) and a gravity lane (wall above):
/// straight and diagonal keys along the wall, off the wall's end, into an inner corner; a gravity walk's start, stop
/// and turn; at full speed into a wall, a grille and a thin window (jetpack and a fast drift in zero g). Each part
/// starts at least 3 tiles from where the last ended (tgdrift.py splits the film there). Lines "ODDRIFT slide ..."
/// carry the server's place each tick; tgdrift.py judges them and the drawn place per frame.
/datum/odround_extra/drift/proc/run_slidefilm(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	var/list/b = find_block(z0, 32, 10)
	if(!b)
		log_line("FAIL slide: no clear block")
		return
	var/bx = b[1]
	var/by = b[2]
	// Zero-g lane by+1: above it station windows (plating and a full-tile window, objs: bx+2..8) then walls (bx+9..14),
	// a wall at its west end; walls / a grille at bx+22 in open space
	for(var/x in bx + 2 to bx + 14)
		var/turf/T = locate(x, by + 2, z0)
		if(x <= bx + 8)
			T = T.ChangeTurf(/turf/open/floor/plating/airless)
			new /obj/structure/window/reinforced/fulltile(T)
		else
			T.ChangeTurf(/turf/closed/wall/r_wall)
	var/turf/W = locate(bx + 1, by + 1, z0)
	W.ChangeTurf(/turf/closed/wall/r_wall)
	W = locate(bx + 22, by + 3, z0)
	W.ChangeTurf(/turf/closed/wall/r_wall)
	new /obj/structure/grille(locate(bx + 22, by + 4, z0))
	// Gravity block by+5..by+8: lane by+6, walls above (by+7, bx+2..14), at its west end and at bx+22; a grille
	// (by+5) and a thin window on the east side of bx+20 (by+8)
	for(var/turf/T as anything in block(locate(bx + 1, by + 5, z0), locate(bx + 30, by + 8, z0)))
		T = T.ChangeTurf(/turf/open/floor/plating/airless)
		T.AddElement(/datum/element/forced_gravity, 1)
	for(var/x in bx + 2 to bx + 14)
		var/turf/T = locate(x, by + 7, z0)
		if(x <= bx + 8)
			new /obj/structure/window/reinforced/fulltile(T)
		else
			T.ChangeTurf(/turf/closed/wall/r_wall)
	W = locate(bx + 1, by + 6, z0)
	W.ChangeTurf(/turf/closed/wall/r_wall)
	W = locate(bx + 22, by + 6, z0)
	W.ChangeTurf(/turf/closed/wall/r_wall)
	new /obj/structure/grille(locate(bx + 22, by + 5, z0))
	var/obj/structure/window/reinforced/thin = new(locate(bx + 20, by + 8, z0))
	thin.setDir(EAST)
	var/zg = by + 1
	var/gr = by + 6
	__odround_zg_pick(C, TRUE)
	__odround_grav_pick(C, TRUE)
	C.fps = 60
	to_centre(M, locate(bx + 3, zg, z0))
	sleep(10)
	log_line("slide area bx=[bx] by=[by] speed=[10 / M.cached_multiplicative_slowdown] tick=[world.tick_lag]")
	log_line("slidefilm fps=60 walk_delay=[M.cached_multiplicative_slowdown] t=[world.time]")
	sleep(20) // tgdrift.py starts the film
	slide_part(C, M, "zg straight", locate(bx + 3, zg, z0), list(EAST), list(12))
	slide_part(C, M, "gr straight", locate(bx + 3, gr, z0), list(EAST), list(12))
	slide_part(C, M, "zg diagonal", locate(bx + 3, zg, z0), list(NORTHEAST), list(12))
	slide_part(C, M, "gr diagonal", locate(bx + 3, gr, z0), list(NORTHEAST), list(12))
	// Zero g eases up to speed: longer, to get past the wall's end with the key still held
	slide_part(C, M, "zg wall end", locate(bx + 11, zg, z0), list(NORTHEAST), list(20))
	slide_part(C, M, "gr wall end", locate(bx + 11, gr, z0), list(NORTHEAST), list(14))
	slide_part(C, M, "zg corner", locate(bx + 4, zg, z0), list(NORTHWEST), list(12))
	slide_part(C, M, "gr corner", locate(bx + 4, gr, z0), list(NORTHWEST), list(12))
	slide_part(C, M, "zg straight 2", locate(bx + 6, zg, z0), list(EAST), list(4))
	slide_part(C, M, "gr start stop", locate(bx + 3, gr, z0), list(EAST), list(8))
	slide_part(C, M, "gr turn", locate(bx + 3, gr, z0), list(EAST, SOUTH), list(6, 2))
	slide_part(C, M, "gr into wall", locate(bx + 14, gr, z0), list(EAST), list(24))
	slide_part(C, M, "gr into grille", locate(bx + 14, by + 5, z0), list(EAST), list(24))
	slide_part(C, M, "gr into thin window", locate(bx + 14, by + 8, z0), list(EAST), list(24))
	var/obj/item/tank/jetpack/J = new(M.loc)
	if(M.back)
		M.dropItemToGround(M.back, force = TRUE)
	M.equip_to_slot_if_possible(J, ITEM_SLOT_BACK, disable_warning = TRUE)
	J.configure_jetpack(TRUE, M)
	J.turn_on(M)
	slide_part(C, M, "zg jet into wall", locate(bx + 14, by + 3, z0), list(EAST), list(24))
	slide_part(C, M, "zg jet into grille", locate(bx + 14, by + 4, z0), list(EAST), list(24))
	J.turn_off(M)
	qdel(J)
	// tg's strongest drift (force cap: a tile a tick) into the wall
	to_centre(M, locate(bx + 16, by + 3, z0))
	sleep(4)
	var/list/path = list()
	M.newtonian_move(90, instant = TRUE, drift_force = INERTIA_FORCE_CAP, controlled_cap = INERTIA_FORCE_CAP)
	for(var/k in 1 to 24)
		sleep(world.tick_lag)
		var/list/p = place(M)
		path += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
	QDEL_NULL(M.drift_handler)
	log_line("slide part=zg drift into wall keys=none start=[bx + 16],[by + 3] path=[jointext(path, " ")]")
	__odround_grav_pick(C, FALSE)
	sleep(10)
#endif

#ifdef OPENDREAM_SPACE_DRIFT
/// One part of the slide film: from T's centre, dirs[i] held ticks[i] ticks through keyLoop, then 14 ticks still.
/// Logs the server's place each tick.
/datum/odround_extra/drift/proc/slide_part(client/C, mob/living/carbon/human/M, name, turf/T, list/dirs, list/ticks)
	to_centre(M, T)
	sleep(4)
	QDEL_NULL(M.drift_handler)
	var/list/path = list()
	var/list/keys = list()
	for(var/i in 1 to length(dirs))
		C.intended_direction = dirs[i]
		keys += "[dirs[i]]x[ticks[i]]"
		for(var/k in 1 to ticks[i])
			sleep(world.tick_lag)
			var/list/p = place(M)
			path += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
	C.intended_direction = NONE
	for(var/k in 1 to 14)
		sleep(world.tick_lag)
		var/list/p = place(M)
		path += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
	QDEL_NULL(M.drift_handler)
	log_line("slide part=[name] keys=[jointext(keys, "+")] start=[T.x],[T.y] path=[jointext(path, " ")]")
#endif

/// PHYS-3 film (60 fps): taps of 1, 2, 3 key ticks east beside the zero-g wall, one second apart, first with the pick
/// off (tg's tile steps), then on. tgdrift.py prints where the drawn mob rests after each tap. Leaves the pick on.
/datum/odround_extra/drift/proc/run_tapfilm(client/C, mob/living/carbon/human/M)
	var/yz = y0 - 2
	for(var/x in x0 + 6 to x0 + 14)
		var/turf/T = locate(x, y0 - 3, z0)
		if(!isclosedturf(T))
			T.ChangeTurf(/turf/closed/wall/r_wall)
	C.fps = 60
	__odround_zg_pick(C, FALSE)
	to_centre(M, locate(x0 + 6, yz, z0))
	sleep(10)
	log_line("tapfilm fps=60 walk_delay=[M.cached_multiplicative_slowdown] t=[world.time]")
	sleep(20) // tgdrift.py starts the film
	for(var/on in list(FALSE, TRUE))
		if(on)
			__odround_zg_pick(C, TRUE)
			to_centre(M, locate(x0 + 6, yz, z0))
			sleep(5)
		for(var/ticks in list(1, 2, 3))
			C.intended_direction = EAST
			for(var/k in 1 to ticks)
				sleep(world.tick_lag)
			C.intended_direction = NONE
			sleep(10)
			var/list/info = od_drift_info(M)
			log_line("tap pick=[on] key=[ticks] x=[M.x] rest=[info ? round(info[3], 0.01) : 0]")
	__odround_zg_pick(C, TRUE)

#ifdef OPENDREAM_SPACE_DRIFT
/// Keys through keyLoop from T's centre: dirs[i] held ticks[i] ticks, then still till it rests. list(moved along the
/// first key, rest offset x, rest offset y)
/datum/odround_extra/drift/proc/zgfine_tap(client/C, mob/living/carbon/human/M, turf/T, list/dirs, list/ticks)
	to_centre(M, T)
	sleep(4)
	QDEL_NULL(M.drift_handler)
	var/list/p0 = place(M)
	for(var/i in 1 to length(dirs))
		C.intended_direction = dirs[i]
		for(var/k in 1 to ticks[i])
			sleep(world.tick_lag)
	C.intended_direction = NONE
	var/list/last = place(M)
	for(var/k in 1 to 40)
		sleep(world.tick_lag)
		var/list/p = place(M)
		if(p[1] == last[1] && p[2] == last[2] && !M.drift_handler)
			break
		last = p
	QDEL_NULL(M.drift_handler)
	var/list/p = place(M)
	var/d = dirs[1]
	var/along = (d & (EAST|WEST)) ? (p[1] - p0[1]) * ((d & EAST) ? 1 : -1) : (p[2] - p0[2]) * ((d & NORTH) ? 1 : -1)
	var/list/info = od_drift_info(M)
	return list(round(along, 0.01), info ? round(info[3], 0.01) : 0, info ? round(info[4], 0.01) : 0)
#endif

/// tgdrift.py --only-diag: what a zero-g key does in each place (beside a wall, on lattice, beside a grille or a
/// window, a wall only diagonal, magboots, jetpacks with and without stabilisers, a floor with gravity). Each: taps of
/// 1, 2, 4 ticks and a hold through keyLoop; the server's place each tick. Lines "ODDRIFT zgd ...".
/datum/odround_extra/drift/proc/run_zgdiag(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	for(var/x in x0 + 1 to x0 + 12)
		var/turf/T = locate(x, y0 + 3, z0)
		T.ChangeTurf(/turf/closed/wall/r_wall)
	for(var/x in x0 + 16 to x0 + 31)
		var/turf/T = locate(x, y0 + 3, z0)
		if(x < x0 + 24)
			new /obj/structure/grille(T)
		else
			new /obj/structure/window/reinforced/fulltile(T)
	for(var/x in x0 + 3 to x0 + 14)
		new /obj/structure/lattice(locate(x, y0 - 1, z0))
	var/turf/diag_wall = locate(x0 + 28, y0, z0)
	diag_wall.ChangeTurf(/turf/closed/wall/r_wall)
	// A floor with no gravity (a zero-g room): magboots hold there, not over space
	for(var/x in x0 + 16 to x0 + 26)
		var/turf/T = locate(x, y0 + 1, z0)
		T.ChangeTurf(/turf/open/floor/plating/airless)
	C.fps = 60
	log_line("zgd area x0=[x0] y0=[y0] tick_lag=[world.tick_lag] walk_delay=[M.cached_multiplicative_slowdown] intent=[M.move_intent]")
	var/list/places = list(
		"floor" = list(locate(x0 + 1, y0, z0), EAST),
		"wall" = list(locate(x0 + 3, y0 + 2, z0), EAST),
		"lattice" = list(locate(x0 + 3, y0 - 1, z0), EAST),
		"grille" = list(locate(x0 + 16, y0 + 2, z0), EAST),
		"window" = list(locate(x0 + 24, y0 + 2, z0), EAST),
		"diagonal" = list(locate(x0 + 27, y0 - 1, z0), WEST),
		"open" = list(locate(x0 + 18, y0 - 3, z0), EAST),
		"floor no gravity" = list(locate(x0 + 17, y0 + 1, z0), EAST))
	__odround_zg_pick(C, FALSE)
	zgplace(C, M, "wall, pick off", places["wall"])
	__odround_zg_pick(C, TRUE)
	for(var/name in list("floor", "wall", "lattice", "grille", "window", "diagonal", "open", "floor no gravity"))
		zgplace(C, M, name, places[name])
	var/obj/item/clothing/shoes/magboots/B = new(M.loc)
	if(M.shoes)
		M.dropItemToGround(M.shoes, force = TRUE)
	M.equip_to_slot_if_possible(B, ITEM_SLOT_FEET, disable_warning = TRUE)
	B.attack_self(M)
	log_line("zgd magboots worn=[M.shoes == B] on=[B.magpulse]")
	zgplace(C, M, "magboots wall", places["wall"])
	zgplace(C, M, "magboots floor no gravity", places["floor no gravity"])
	B.attack_self(M)
	qdel(B)
	var/obj/item/tank/jetpack/J = new(M.loc)
	if(M.back)
		M.dropItemToGround(M.back, force = TRUE)
	M.equip_to_slot_if_possible(J, ITEM_SLOT_BACK, disable_warning = TRUE)
	zgplace(C, M, "jetpack off, open", places["open"])
	for(var/stab in list(TRUE, FALSE))
		J.configure_jetpack(stab, M)
		J.turn_on(M)
		zgplace(C, M, "jetpack stab=[stab], open", places["open"])
		zgplace(C, M, "jetpack stab=[stab], wall", places["wall"])
		J.turn_off(M)
	qdel(J)
#endif

#ifdef OPENDREAM_SPACE_DRIFT
/datum/odround_extra/drift/proc/zgplace(client/C, mob/living/carbon/human/M, name, list/where)
	var/turf/start = where[1]
	var/dir = where[2]
	to_centre(M, start)
	sleep(2)
	log_line("zgd place [name] at [start.x],[start.y] gravity=[M.has_gravity()] spacemove=[M.Process_Spacemove(dir)] wants=[M.od_zerog_wants()] speed=[10 / M.cached_multiplicative_slowdown]")
	for(var/ticks in list(1, 2, 4, 20))
		zgtap(C, M, name, start, dir, ticks)

/// Where M is, in tiles, with its offset between tiles
/datum/odround_extra/drift/proc/place(mob/M)
	var/list/i = od_drift_info(M)
	return list(M.x + (i ? i[3] : 0), M.y + (i ? i[4] : 0))

/// A key held `ticks` ticks through keyLoop, the place sampled each tick till `after` ticks after the release
/datum/odround_extra/drift/proc/zgtap(client/C, mob/living/carbon/human/M, name, turf/start, dir, ticks, after = 30)
	to_centre(M, start)
	sleep(6)
	QDEL_NULL(M.drift_handler)
	var/list/p0 = place(M)
	var/ax = (dir & (EAST|WEST)) ? 1 : 2
	var/sign = (dir & (EAST|NORTH)) ? 1 : -1
	var/list/path = list()
	var/walk = 0
	var/body = 0
	var/handler = 0
	var/frac = 0
	var/steps = 0
	var/keys = 0
	var/turf/last_loc = M.loc
	var/last_key = M.od_zg_tick
	var/still_at = 0
	var/last_along = 0
	var/t0 = world.time
	C.intended_direction = dir
	for(var/i in 1 to ticks + after)
		sleep(world.tick_lag)
		if(i == ticks)
			C.intended_direction = NONE
		if(M.od_zg_tick != last_key)
			keys++
			last_key = M.od_zg_tick
		if(M.loc != last_loc)
			steps++
			last_loc = M.loc
		var/list/p = place(M)
		var/along = round((p[ax] - p0[ax]) * sign, 0.01)
		path += along
		if(along != last_along)
			still_at = i
			last_along = along
		var/list/info = od_drift_info(M)
		walk |= !!M.od_zg_key
		handler |= !!M.drift_handler
		if(info && (info[1] || info[2]))
			body = 1
		if(info && abs(info[ax + 2]) > 0.02)
			frac++
	C.intended_direction = NONE
	var/list/info = od_drift_info(M)
	log_line("zgd [name] key=[ticks] walk=[walk] body=[body] tgdrift=[handler] keyticks=[keys] tiles_entered=[steps] moved=[last_along] rest=[info ? round(info[3], 0.01) : 0],[info ? round(info[4], 0.01) : 0] still_from=[still_at] frac_ticks=[frac] t=[world.time - t0] path=[jointext(path, " ")]")
	QDEL_NULL(M.drift_handler)
#else
/datum/odround_extra/drift/proc/zgplace(client/C, mob/living/carbon/human/M, name, list/where)
	return
#endif

/// SHUTTLE-23: a click on a flying hull puts the mob on the ship's grid. The mining shuttle flies in clear space,
/// drifting and turning; the player takes hold (od_auto_hold, as the click), crawls along the hull both ways, then
/// lets go by the verb (detach: tg's drift at the hull's velocity). Films at 20, 60, 240 fps. Then a let go by moving
/// away, and a dock at its own port with a holder (put on the station where it is).
/datum/odround_extra/drift/proc/run_hold(client/C, mob/living/carbon/human/M)
	var/obj/docking_port/mobile/port
	for(var/obj/docking_port/mobile/candidate as anything in SSshuttle.mobile_docking_ports)
		if(findtext(candidate.shuttle_id, "mining"))
			port = candidate
			break
	if(!port)
		log_line("hold: no mining shuttle")
		return
	var/datum/od_ship/S = port.get_od_ship()
	var/reason = S.launch(M)
	var/until = world.time + 150
	while(world.time < until && !S.flying)
		sleep(world.tick_lag)
	if(!S.flying)
		log_line("FAIL hold: shuttle did not fly ([reason])")
		return
	// Where it flew from: the dock at the end goes back there
	var/home_x = S.grid.x
	var/home_y = S.grid.y
	var/home_angle = S.grid.angle
	S.grid.collide = FALSE
	for(var/fps in list(20, 60, 240))
		if(!hold_beside(M, S, x0 + 26, y0))
			return
		C.fps = fps
		sleep(10)
		log_line("holdfilm fps=[fps] walk_delay=[M.cached_multiplicative_slowdown] t=[world.time]")
		var/t0 = world.time
		sleep(20)
		var/held = od_auto_hold(M, S)
		log_line("hold held=[held] on_grid=[M.z == S.grid.ship_z] x=[M.x] y=[M.y]")
		if(M.z != S.grid.ship_z)
			log_line("FAIL hold: not on the ship's grid")
		S.grid.set_velocity(0.5, 0, 10)
		sleep(10)
		// Along the hull's north side: a key is in the ship's frame once the mob is on its grid
		press(C, EAST, 3)
		sleep(10)
		log_line("hold crawl east on_grid=[M.z == S.grid.ship_z] x=[M.x] y=[M.y] info=[json_encode(od_drift_info(M))]")
		press(C, WEST, 5)
		sleep(10)
		log_line("hold crawl west on_grid=[M.z == S.grid.ship_z] x=[M.x] y=[M.y] angle=[round(S.grid.angle)] info=[json_encode(od_drift_info(M))]")
		if(M.z != S.grid.ship_z)
			log_line("FAIL hold: let go while crawling along the hull")
		// Let go by the verb (detach): tg's drift at the hull's velocity
		M.od_let_go_hull()
		sleep(1)
		var/list/info = od_drift_info(M)
		var/atom/backup = M.get_spacemove_backup(0, TRUE)
		log_line("hold detach on_grid=[M.z == S.grid.ship_z] handler=[M.drift_handler?.type] info=[json_encode(info)] hold=[M.Process_Spacemove(0, TRUE)] backup=[backup?.type] at [backup?.x],[backup?.y] gravity=[M.has_gravity()] ship speed [S.grid.speed]")
		if(!M.drift_handler || !info || (!info[1] && !info[2]))
			log_line("FAIL hold: let go by detach is not tg's drift with the hull's velocity")
		sleep(20)
		log_line("hold detach 1 s info=[json_encode(od_drift_info(M))]")
		S.grid.set_velocity(0, 0, 0)
		qdel(M.drift_handler)
		sleep(max(10, t0 + 170 - world.time))
	// Moving away lets go too
	if(hold_beside(M, S, x0 + 26, y0) && od_auto_hold(M, S))
		S.grid.set_velocity(0.5, 0, 0)
		sleep(5)
		press(C, NORTH, 6)
		sleep(10)
		log_line("hold away on_grid=[M.z == S.grid.ship_z] handler=[!!M.drift_handler] info=[json_encode(od_drift_info(M))]")
		S.grid.set_velocity(0, 0, 0)
		qdel(M.drift_handler)
	// A dock with a holder: back over its dock, hold, dock: it is put on the station where it is
	var/obj/docking_port/stationary/home = port.previous
	S.grid.set_velocity(0, 0, 0)
	S.grid.place(home_x, home_y, home_angle)
	S.grid.collide = TRUE
	sleep(2)
	var/turf/spot
	var/turf/home_turf = locate(round(home_x), round(home_y), S.grid.host_z)
	for(var/turf/T as anything in RANGE_TURFS(8, home_turf))
		if(!isspaceturf(T) || T.density)
			continue
		M.forceMove(T)
		if(od_hull_near(M) && od_auto_hold(M, S))
			spot = T
			break
	if(!spot || !home)
		log_line("hold dock: no space beside the hull at the dock ([home])")
	else
		var/ship_z = S.grid.ship_z
		var/host_z = S.grid.host_z
		log_line("hold dock held z=[M.z] ship_z=[ship_z] host_z=[home_turf.z] attached=[(M in S.grid.attached) ? 1 : 0] at [spot.x],[spot.y]")
		var/reason = S.dock_at(home, M)
		var/until = world.time + 60
		while(world.time < until && S.flying)
			sleep(world.tick_lag)
		var/turf/at = get_turf(M)
		log_line("hold dock reason=[reason || "ok"] docked=[!S.flying] on_station_level=[M.z == host_z] z=[M.z] (ship level [ship_z]) turf=[at?.type] dense=[at?.density] place=[at?.x],[at?.y]")
		if(S.flying || M.z != host_z || at?.density)
			log_line("FAIL hold dock: the holder is not put on the station")
	log_line("hold done")

/// The ship still at x, y, 0 deg; M in space beside its north edge. FALSE if there is no such place.
/datum/odround_extra/drift/proc/hold_beside(mob/living/M, datum/od_ship/S, x, y)
	S.grid.set_velocity(0, 0, 0)
	S.grid.place(x, y, 0)
	sleep(2)
	for(var/ty in y + 12 to y step -1)
		var/turf/T = locate(x, ty, z0)
		if(!isspaceturf(T))
			continue
		M.forceMove(T)
		if(od_hull_near(M))
			// Nothing else to hold on to round it (lattices, catwalks), so a let go drifts
			for(var/turf/R as anything in RANGE_TURFS(3, T))
				if(!isspaceturf(R))
					log_line("hold beside: not space near [R.x],[R.y]: [R.type]")
				for(var/obj/O in R)
					log_line("hold beside: removed [O.type] at [R.x],[R.y]")
					qdel(O)
			return TRUE
	log_line("FAIL no place beside the hull")
	return FALSE

/// Items: a throw into space ends in a drift; a resting item is picked up; many items drift at once (the time
/// the engine takes is in the server log, DRIFTTIME, with OPENDREAM_GRID_TIMING=1)
/datum/odround_extra/drift/proc/run_items(mob/living/carbon/M)
	M.forceMove(locate(x0 + 9, y0, z0))
	var/obj/item/wrench/W = new(M.loc)
	W.throw_at(locate(x0 + 14, y0, z0), 4, 2, M)
	sleep(40)
	var/list/info = od_drift_info(W)
	log_line("thrown x=[W.x] handler=[!!W.drift_handler] engine=[OD_ENGINE_DRIFT(W)] info=[json_encode(info)]")
	qdel(W.drift_handler)
	sleep(2)
	info = od_drift_info(W)
	log_line("item rest info=[json_encode(info)]")
	M.forceMove(locate(W.x - 1, y0, z0))
	var/held = M.put_in_hands(W)
	log_line("picked up held=[held] in_hand=[W.loc == M] info=[json_encode(od_drift_info(W))]")
	qdel(W)
	var/list/items = list()
	var/count = 300
	for(var/i in 1 to count)
		var/obj/item/wrench/I = new(locate(x0 + rand(12, 30), y0 + rand(-3, 3), z0))
		items += I
		I.newtonian_move(rand(0, 359), drift_force = rand(1, 5))
	var/drifting = 0
	for(var/obj/item/I as anything in items)
		if(I.drift_handler)
			drifting++
	log_line("items count=[count] drifting=[drifting] t=[world.time]")
	sleep(60)
	drifting = 0
	for(var/obj/item/I as anything in items)
		if(I.drift_handler)
			drifting++
	log_line("items after 6 s drifting=[drifting] t=[world.time]")
	for(var/obj/item/I as anything in items)
		qdel(I)

/// MOVE-67 (playtest 3), server checks only, both picks on, in a powered test room with gravity, then in one with no
/// gravity (lattice everywhere to hold). gap: a NE key a tile below a wall row closes to the wall, then slides. push: a
/// crate is pushed at contact, not from up to a tile away. thin: a NE key along thin windows on the north edges of its
/// row slides. door: a walk north at an airlock with an offset across keeps it till contact, then goes through. door2:
/// the same at two airlocks side by side: both open, it goes through off its row. Then (gravity block only) ninja: the
/// energy katana's dash in space with the zero-g pick. Lines "ODDRIFT pt3 ..." and "ODDRIFT FAIL pt3 ...".
/datum/odround_extra/drift/proc/run_pt3(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	__odround_grav_pick(C, TRUE)
	__odround_zg_pick(C, TRUE)
	for(var/mode in list("gr", "zg"))
		run_pt3_block(C, M, mode)
	__odround_grav_pick(C, FALSE)
	run_pt3_ninja(C, M)
	run_pt3_dash(C, M)
#endif

/datum/odround_extra/drift/proc/run_pt3_block(client/C, mob/living/carbon/human/M, mode)
#ifdef OPENDREAM_SPACE_DRIFT
	var/list/b = find_block(z0, 26, 16)
	if(!b)
		log_line("FAIL pt3: no clear block")
		return
	var/bx = b[1]
	var/by = b[2]
	var/zg = mode == "zg"
	var/area/room = GLOB.areas_by_type[/area/misc/testroom] || new /area/misc/testroom
	for(var/turf/T as anything in block(locate(bx, by, z0), locate(bx + 25, by + 15, z0)))
		if(zg)
			new /obj/structure/lattice(T)
		else
			T = T.ChangeTurf(/turf/open/floor/plating)
		T.change_area(T.loc, room)
		T.AddElement(/datum/element/forced_gravity, zg ? 0 : 1)
	for(var/x in bx + 1 to bx + 14)
		var/turf/T = locate(x, by + 3, z0)
		T.ChangeTurf(/turf/closed/wall/r_wall)
	var/obj/structure/closet/crate/crate = new(locate(bx + 8, by + 6, z0))
	for(var/x in bx + 1 to bx + 14)
		var/obj/structure/window/reinforced/thin = new(locate(x, by + 9, z0))
		thin.setDir(NORTH)
	for(var/x in bx + 1 to bx + 15)
		if(x != bx + 5 && x != bx + 11 && x != bx + 12)
			var/turf/T = locate(x, by + 13, z0)
			T.ChangeTurf(/turf/closed/wall/r_wall)
	var/obj/machinery/door/airlock/public/glass/door = new(locate(bx + 5, by + 13, z0))
	var/obj/machinery/door/airlock/public/glass/door_a = new(locate(bx + 11, by + 13, z0))
	var/obj/machinery/door/airlock/public/glass/door_b = new(locate(bx + 12, by + 13, z0))
	var/speed = 10 / M.cached_multiplicative_slowdown
	// Tiles a tick; the mob's speed differs by round (job, gear): tick counts scale to walk the same tiles
	var/step = speed * world.tick_lag / 10
	var/scale = max(1, (1 / 3) / step)
	if(zg)
		scale *= 1.5 // zero g eases up to speed
	log_line("pt3 [mode] area bx=[bx] by=[by] speed=[speed] tick=[world.tick_lag] gravity=[M.has_gravity()] picks=[od_grav_walk(C)],[od_zerog_walk(C)] scale=[scale]")

	// gap: from two tiles below the wall row, NE: in the row below the wall it closes the half tile at the diagonal's
	// speed, then slides flush
	var/list/path = pt3_walk(C, M, locate(bx + 2, by + 1, z0), NORTHEAST, round(14 * scale) + 1)
	var/late = 0
	var/last_y = 0
	for(var/list/p in path)
		if(p[4] == by + 2 && p[2] < by + 1.99)
			late++
		last_y = p[2]
	var/list/end = path[length(path)]
	var/moved = end[1] - (bx + 2)
	var/most_late = round(0.5 / (0.7071 * step)) + (zg ? 6 : 2)
	var/ok = late <= most_late && abs(last_y - (by + 2)) < 0.01 && moved >= 3
	log_line("[ok ? "" : "FAIL "]pt3 [mode] gap: ticks off the wall in its row [late] (<= [most_late]), end y [last_y] (want [by + 2]), east [moved] (>= 3) path=[pt3_text(path)]")

	// push: the crate moves first when the mob is at contact (x bx+7)
	to_centre(M, locate(bx + 2, by + 6, z0))
	sleep(6)
	C.intended_direction = EAST
	// The pusher steps into the crate's tile (tg's PushAM): the place a tick before the push is judged
	var/pushed_at = 0
	var/list/prev = place(M)
	for(var/k in 1 to round(24 * scale) + 1)
		sleep(world.tick_lag)
		if(crate.x != bx + 8 && !pushed_at)
			pushed_at = prev[1]
		prev = place(M)
	C.intended_direction = NONE
	ok = pushed_at >= bx + 7 - step - 0.02
	log_line("[ok ? "" : "FAIL "]pt3 [mode] push: a tick before the crate moved the mob was at [pushed_at] (contact [bx + 7], a tick is [step])")
	qdel(crate)

	// thin: thin windows on the north edges of its own row, NE slides east, with no jump
	path = pt3_walk(C, M, locate(bx + 2, by + 9, z0), NORTHEAST, round(12 * scale) + 1)
	end = path[length(path)]
	moved = end[1] - (bx + 2)
	var/jump = 0
	var/last_x = path[1][1] // the first sample can hold two ticks (the key read in its own tick)
	for(var/list/p in path)
		jump = max(jump, abs(p[1] - last_x))
		last_x = p[1]
	ok = moved >= 2.5 && end[2] <= by + 9.01 && jump <= step * 1.05 + 0.01
	log_line("[ok ? "" : "FAIL "]pt3 [mode] thin: east [moved] (>= 2.5), end y [end[2]], largest step [jump] (a tick is [step]) path=[pt3_text(path)]")

	// door: a tap east (offset across about 0.3), then north at the airlock: offset kept till contact, then through
	to_centre(M, locate(bx + 5, by + 11, z0))
	sleep(6)
	C.intended_direction = EAST
	sleep(world.tick_lag * max(1, round(0.3 / step)))
	C.intended_direction = NONE
	sleep(4)
	var/list/rest = place(M)
	var/offset = rest[1] - (bx + 5)
	path = pt3_walk(C, M, null, NORTH, round(50 * scale) + 1)
	var/at_contact = null
	for(var/list/p in path)
		if(p[2] >= by + 11.99 && isnull(at_contact))
			at_contact = p[1] - (bx + 5)
	end = path[length(path)]
	ok = offset > 0.1 && !isnull(at_contact) && abs(at_contact - offset) < 0.01
	log_line("[ok ? "" : "FAIL "]pt3 [mode] door: offset [offset] at rest, [at_contact] at contact (kept)")
	ok = end[2] >= by + 13.5 && abs(end[1] - (bx + 5)) < 0.01
	log_line("[ok ? "" : "FAIL "]pt3 [mode] door through: end [end[1]],[end[2]] (want x [bx + 5], y >= [by + 13.5]) door density [door.density] path=[pt3_text(path)]")

	// door2: the same between two airlocks side by side (x bx+11, bx+12), off its row toward the second: both open,
	// the offset is kept all the way through
	to_centre(M, locate(bx + 11, by + 11, z0))
	sleep(6)
	C.intended_direction = EAST
	sleep(world.tick_lag * max(1, round(0.3 / step)))
	C.intended_direction = NONE
	sleep(4)
	rest = place(M)
	offset = rest[1] - (bx + 11)
	path = pt3_walk(C, M, null, NORTH, round(50 * scale) + 1)
	var/most_off = 0
	for(var/list/p in path)
		most_off = max(most_off, abs(p[1] - (bx + 11) - offset))
	end = path[length(path)]
	ok = offset > 0.1 && most_off < 0.01 && end[2] >= by + 13.5
	log_line("[ok ? "" : "FAIL "]pt3 [mode] door2: offset [offset] at rest, most off it [most_off], end [end[1]],[end[2]] (want y >= [by + 13.5]) doors density [door_a.density],[door_b.density] path=[pt3_text(path)]")
#endif

/// The energy katana's dash with the zero-g pick on, in the open space past the strip's wall (x0 + 21): at rest
/// between tiles beside the wall, then drifting. By the action's proc and by a right click.
/datum/odround_extra/drift/proc/run_pt3_ninja(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	__odround_zg_pick(C, TRUE)
	M.drop_all_held_items()
	var/obj/item/energy_katana/K = new(M.loc)
	M.put_in_active_hand(K)
	for(var/how in list("proc", "click", "real"))
		// At rest: beside the wall, a 1-tick tap west (rests between tiles), then a dash 4 west and 2 north
		to_centre(M, locate(x0 + 20, y0, z0))
		sleep(6)
		C.intended_direction = WEST
		sleep(world.tick_lag)
		C.intended_direction = NONE
		sleep(6)
		var/list/before = place(M)
		var/turf/target = locate(x0 + 16, y0 + 2, z0)
		var/done = pt3_dash(C, M, K, target, how)
		sleep(world.tick_lag * 2)
		var/near = get_dist(M, target)
		sleep(world.tick_lag * 8)
		var/ok = done && near <= 0
		log_line("[ok ? "" : "FAIL "]pt3 ninja rest [how]: from [before[1]],[before[2]] dash=[done] to [target.x],[target.y]: after 2 ticks [near] tiles off, after 10 at [M.x],[M.y] info=[json_encode(od_drift_info(M))]")
		// Drifting east at force 1, then a dash 3 north of where it is
		to_centre(M, locate(x0 + 13, y0 - 2, z0))
		sleep(4)
		M.newtonian_move(90, instant = TRUE, drift_force = 1, controlled_cap = 1)
		sleep(world.tick_lag * 6)
		target = locate(M.x, M.y + 3, z0)
		done = pt3_dash(C, M, K, target, how)
		sleep(world.tick_lag * 2)
		ok = done && M.y == target.y && abs(M.x - target.x) <= 1
		log_line("[ok ? "" : "FAIL "]pt3 ninja drift [how]: dash=[done] to [target.x],[target.y]: after 2 ticks at [M.x],[M.y] handler=[!!M.drift_handler] info=[json_encode(od_drift_info(M))]")
		QDEL_NULL(M.drift_handler)
		// Walking (zero-g walk, key held) north beside the wall, then a dash 3 west with the key still held
		to_centre(M, locate(x0 + 20, y0 - 1, z0))
		sleep(4)
		C.intended_direction = NORTH
		sleep(world.tick_lag * 3)
		target = locate(x0 + 17, M.y, z0)
		done = pt3_dash(C, M, K, target, how)
		sleep(world.tick_lag * 2)
		C.intended_direction = NONE
		// The key stays held (a real click comes a few ticks late): it walks or drifts on north, so only x is judged
		ok = done && abs(M.x - target.x) <= 1
		log_line("[ok ? "" : "FAIL "]pt3 ninja walk [how]: dash=[done] to [target.x],[target.y]: after 2 ticks at [M.x],[M.y] handler=[!!M.drift_handler] info=[json_encode(od_drift_info(M))]")
		sleep(10)
		QDEL_NULL(M.drift_handler)
	qdel(K)
	__odround_zg_pick(C, FALSE)
#endif

/// The user: "dashed and got pulled back" while drifting. Dashes with real momentum in space (zero-g pick off, as
/// tg): a strong drift, a push off the wall (a key step into space), a throw; across the motion and against it.
/// Pulled back: at a tick after the dash it is nearer where it was than the target.
/datum/odround_extra/drift/proc/run_pt3_dash(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	__odround_zg_pick(C, FALSE)
	M.drop_all_held_items()
	var/obj/item/energy_katana/K = new(M.loc)
	M.put_in_active_hand(K)
	for(var/kind in list("strong drift", "push off", "thrown"))
		for(var/way in list("across", "against"))
			QDEL_NULL(M.drift_handler)
			M.throwing?.finalize(FALSE)
			// Push off and throw start beside the strip's wall; the strong drift in open space (nothing to hold)
			to_centre(M, locate(kind == "strong drift" ? x0 + 18 : x0 + 20, y0, z0))
			sleep(6)
			switch(kind)
				if("strong drift")
					M.newtonian_move(270, instant = TRUE, drift_force = 8, controlled_cap = 8)
				if("push off")
					C.intended_direction = WEST
					sleep(world.tick_lag)
					C.intended_direction = NONE
				if("thrown")
					pt3_throw_ended = FALSE
					M.throw_at(locate(x0 + 12, y0, z0), 10, 3, callback = CALLBACK(src, PROC_REF(pt3_throw_end)))
			sleep(world.tick_lag * 4)
			var/list/from = place(M)
			// All go west: against is east, short of the wall (it hides what is past it from view())
			var/turf/target = way == "across" ? locate(M.x, M.y + 3, z0) : locate(min(M.x + 4, x0 + 20), M.y, z0)
			var/done = pt3_dash(C, M, K, target, "proc")
			var/list/seen = list()
			var/list/p
			for(var/k in 1 to 8)
				sleep(world.tick_lag)
				p = place(M)
				seen += "[round(p[1], 0.01)],[round(p[2], 0.01)]"
			// A drift that goes on keeps its way (tg's rule, as on BYOND). A drift that ended there (something to hold)
			// must stay at the target: it ran on along its old way, back toward where it came from. A throw ends at the
			// dash (the user: "end the throw"; tg's thrownthing homed on its target from there): it stays. A dash of
			// one tile glides.
			var/far = max(abs(from[1] - target.x), abs(from[2] - target.y)) >= 1.5
			var/stopped = !M.drift_handler && !M.throwing
			var/at_target = (p[1] - target.x) ** 2 + (p[2] - target.y) ** 2 < 0.0025
			var/ok = done && (!far || !stopped || at_target)
			if(kind == "thrown")
				ok = done && !M.throwing && at_target && pt3_throw_ended
			log_line("[ok ? "" : "FAIL "]pt3 dash [kind] [way]: dash=[done] from [round(from[1], 0.01)],[round(from[2], 0.01)] to [target.x],[target.y] handler=[!!M.drift_handler] throwing=[!!M.throwing] callback ran=[pt3_throw_ended] path=[jointext(seen, " ")]")
	QDEL_NULL(M.drift_handler)
	qdel(K)
#endif

/datum/odround_extra/drift/proc/pt3_throw_end()
	pt3_throw_ended = TRUE

/// One dash: by the katana action's proc, or by a right click on the turf as the player does
/datum/odround_extra/drift/proc/pt3_dash(client/C, mob/living/carbon/human/M, obj/item/energy_katana/K, turf/target, how)
	K.jaunt.current_charges = K.jaunt.max_charges
	if(how == "proc")
		return K.jaunt.teleport(M, target)
	var/turf/from = M.loc
	M.next_move = 0
	if(how == "click")
		M.ClickOn(target, "right=1;icon-x=16;icon-y=16;screen-loc=1:16,1:16")
		return M.loc != from
	// A right click by the real client (tgdrift.py) at the target's middle on the map, the view round the drawn mob
	var/list/view_size = getviewsize(C.view)
	var/list/p = place(M)
	var/px = (view_size[1] / 2 + (target.x - p[1])) * world.icon_size
	var/py = (view_size[2] / 2 - (target.y - p[2])) * world.icon_size
	fdel("pt3_click_done.txt")
	pt3_clicks++
	log_line("pt3 click at=[round(px, 0.1)],[round(py, 0.1)] n=[pt3_clicks]")
	var/until = world.time + 100
	while(world.time < until && !fexists("pt3_click_done.txt"))
		sleep(world.tick_lag)
	sleep(world.tick_lag * 2)
	return M.loc != from

/// MOVE-107. The user: "zero-g pixel movement should be the same for the most part as in gravity is, currently if you
/// walk diagonal along a wall or walk into a wall it centers you, which it should not". The same keys from the same
/// places in a room with gravity, a room without (lattice to hold everywhere) and open space beside a hull row: a wall
/// row north with a bolted airlock in it, thin windows on the north edges of a row, a wall's end. Each part logs the
/// server's place each tick; tgdrift.py compares the zero-g places with the gravity ones.
/datum/odround_extra/drift/proc/run_zgwall(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	__odround_grav_pick(C, TRUE)
	__odround_zg_pick(C, TRUE)
	for(var/mode in list("gr", "zg", "sp"))
		zgwall_block(C, M, mode)
	__odround_grav_pick(C, FALSE)
#endif

/datum/odround_extra/drift/proc/zgwall_block(client/C, mob/living/carbon/human/M, mode)
#ifdef OPENDREAM_SPACE_DRIFT
	var/list/b = find_block(z0, 26, 14)
	if(!b)
		log_line("FAIL no clear block for zgwall")
		return
	var/bx = b[1]
	var/by = b[2]
	var/area/room = GLOB.areas_by_type[/area/misc/testroom] || new /area/misc/testroom
	for(var/turf/T as anything in block(locate(bx, by, z0), locate(bx + 25, by + 13, z0)))
		if(mode == "gr")
			T = T.ChangeTurf(/turf/open/floor/plating/airless)
		else if(mode == "zg")
			new /obj/structure/lattice(T)
		T.change_area(T.loc, room)
		T.AddElement(/datum/element/forced_gravity, mode == "gr" ? 1 : 0)
	// Row by+5: the wall, its end at bx+14, a bolted airlock at bx+10. Row by+10: thin windows on the north edges
	for(var/x in bx + 1 to bx + 14)
		if(x == bx + 10)
			var/obj/machinery/door/airlock/public/glass/door = new(locate(x, by + 5, z0))
			door.bolt()
			continue
		var/turf/T = locate(x, by + 5, z0)
		T.ChangeTurf(/turf/closed/wall/r_wall)
	for(var/x in bx + 1 to bx + 14)
		var/obj/structure/window/reinforced/thin = new(locate(x, by + 10, z0))
		thin.setDir(NORTH)
	log_line("zgwall area mode=[mode] bx=[bx] by=[by] speed=[10 / M.cached_multiplicative_slowdown] tick=[world.tick_lag] gravity=[M.has_gravity()]")
	// name, start tile, offset, then keys and ticks
	zgwall_part(C, M, mode, "into wall", bx + 4, by + 4, 0.3, -0.4, list(NORTH), list(12))
	zgwall_part(C, M, mode, "into wall from west offset", bx + 4, by + 4, -0.3, -0.4, list(NORTH), list(12))
	zgwall_part(C, M, mode, "along then into wall", bx + 3, by + 4, 0, -0.45, list(EAST, NORTH), list(8, 12))
	zgwall_part(C, M, mode, "diagonal along wall", bx + 3, by + 4, 0.2, -0.45, list(NORTHEAST), list(14))
	zgwall_part(C, M, mode, "diagonal then straight along", bx + 3, by + 4, 0.2, -0.45, list(NORTHEAST, EAST), list(5, 12))
	zgwall_part(C, M, mode, "diagonal then into wall", bx + 3, by + 4, 0.2, -0.45, list(NORTHEAST, NORTH), list(6, 12))
	zgwall_part(C, M, mode, "into shut door", bx + 10, by + 4, 0.3, -0.4, list(NORTH), list(12))
	zgwall_part(C, M, mode, "diagonal past shut door", bx + 8, by + 4, 0.2, 0, list(NORTHEAST), list(14))
	zgwall_part(C, M, mode, "into thin window", bx + 4, by + 10, 0.3, -0.4, list(NORTH), list(12))
	zgwall_part(C, M, mode, "diagonal along thin windows", bx + 3, by + 10, 0.2, -0.45, list(NORTHEAST), list(14))
	zgwall_part(C, M, mode, "straight along thin windows", bx + 3, by + 9, 0.2, 0.3, list(EAST), list(14))
	zgwall_part(C, M, mode, "diagonal off the wall's end", bx + 12, by + 4, 0.2, 0, list(NORTHEAST), list(12))
	// The corner of the wall's end from below: only the corner tile is shut
	zgwall_part(C, M, mode, "into the wall's corner", bx + 15, by + 4, 0.25, -0.4, list(NORTHWEST), list(10))
	if(mode == "gr")
		return
	// Drifts at an angle, no key: into the wall, and a slow one let go at the wall
	for(var/force in list(1, 5))
		to_centre(M, locate(bx + 3, by + 2, z0))
		sleep(4)
		var/list/path = list()
		M.newtonian_move(45, instant = TRUE, drift_force = force)
		for(var/k in 1 to 30)
			sleep(world.tick_lag)
			var/list/p = place(M)
			path += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
		QDEL_NULL(M.drift_handler)
		sleep(4)
		log_line("zgwall part=[mode]|drift force [force] keys=none up=30 path=[jointext(path, " ")]")

/datum/odround_extra/drift/proc/zgwall_part(client/C, mob/living/carbon/human/M, mode, name, x, y, ox, oy, list/dirs, list/ticks)
	to_centre(M, locate(x, y, z0))
	sleep(12) // the glide in ends first
	// Onto the offset in one tick
	od_drift(M, ox * 10 / world.tick_lag, oy * 10 / world.tick_lag, 1)
	sleep(world.tick_lag)
	od_drift_stop(M, 0, 1)
	sleep(world.tick_lag * 5)
	QDEL_NULL(M.drift_handler)
	var/list/path = list()
	var/list/keys = list()
	var/list/s = place(M)
	path += "[round(s[1], 0.001)],[round(s[2], 0.001)]"
	var/up = 0
	for(var/i in 1 to length(dirs))
		C.intended_direction = dirs[i]
		keys += "[dirs[i]]x[ticks[i]]"
		up += ticks[i]
		for(var/k in 1 to ticks[i])
			sleep(world.tick_lag)
			var/list/p = place(M)
			path += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
	C.intended_direction = NONE
	for(var/k in 1 to 12)
		sleep(world.tick_lag)
		var/list/p = place(M)
		path += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
	var/drifting = !!M.drift_handler
	QDEL_NULL(M.drift_handler)
	log_line("zgwall part=[mode]|[name] keys=[jointext(keys, "+")] up=[up] drifting=[drifting] path=[jointext(path, " ")]")
#endif

/// MOVE-107. The user, in space at 40 % time dilation: "you will jump back a bit and that's not acceptable". Each tick
/// is kept busy to 167 % (nothing with load 0): off the strip into a drift, a push off, zero-g walks along the wall and
/// a jetpack, always one way, let go at several points. The film must have no step back.
/datum/odround_extra/drift/proc/run_lagfilm(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	var/yz = y0 - 2
	for(var/x in x0 + 2 to x0 + 30)
		var/turf/T = locate(x, y0 - 3, z0)
		T.ChangeTurf(/turf/closed/wall/r_wall)
	var/obj/item/tank/jetpack/J = new(M.loc)
	if(M.back)
		M.dropItemToGround(M.back, force = TRUE)
	M.equip_to_slot_if_possible(J, ITEM_SLOT_BACK, disable_warning = TRUE)
	C.fps = 60
	lag_loop()
	for(var/load in list(0, 167))
		GLOB_tgdrift_load = 0
		M.forceMove(locate(x0 + 3, yz, z0))
		sleep(10)
		GLOB_tgdrift_load = load
		log_line("lagfilm fps=60 walk_delay=[M.cached_multiplicative_slowdown] load=[load] t=[world.time]")
		var/t0 = world.time
		sleep(20)
		for(var/pick in list(TRUE, FALSE))
			__odround_zg_pick(C, pick)
			sleep(4)
			// Zero-g walks along the wall
			lag_back(M, locate(x0 + 3, yz, z0), "wall pick=[pick]")
			for(var/ticks in list(3, 8, 13))
				press(C, EAST, ticks * world.tick_lag)
				sleep(4)
			// Off the strip into tg's drift, let run, ended by the wall in reach
			lag_back(M, locate(x0 + 8, y0, z0), "strip pick=[pick]")
			press(C, EAST, 60, x0 + 11)
			sleep(15)
			// A jetpack from rest, let go into its drift
			lag_back(M, locate(x0 + 3, y0 + 2, z0), "jetpack pick=[pick]")
			J.configure_jetpack(FALSE, M)
			J.turn_on(M)
			for(var/ticks in list(5, 10))
				press(C, EAST, ticks * world.tick_lag)
				sleep(8)
			// The same with stabilisers: it stops where it is let go
			lag_back(M, locate(x0 + 3, y0 + 2, z0), "stabilisers pick=[pick]")
			J.configure_jetpack(TRUE, M)
			for(var/ticks in list(3, 8, 13))
				press(C, EAST, ticks * world.tick_lag)
				sleep(4)
			J.turn_off(M)
			lag_back(M, locate(x0 + 3, y0 + 2, z0), "drift pick=[pick]")
			M.newtonian_move(90, instant = TRUE, drift_force = 5)
			sleep(12)
			QDEL_NULL(M.drift_handler)
			sleep(4)
		log_line("lagfilm end t=[world.time] took=[world.time - t0]")
		sleep(max(0, t0 + 330 - world.time))
	GLOB_tgdrift_load = 0
	qdel(J)

/datum/odround_extra/drift/proc/lag_back(mob/M, turf/T, name)
	QDEL_NULL(M.drift_handler)
	sleep(4)
	to_centre(M, T)
	log_line("lag part=[name]")
	sleep(6)

/datum/odround_extra/drift/proc/lag_loop()
	set waitfor = FALSE
	while(TRUE)
		sleep(world.tick_lag)
		while(world.tick_usage < GLOB_tgdrift_load)
			continue
#endif

/// tick_usage each tick is held to (0: none)
var/GLOB_tgdrift_load = 0

/// Drifts into a north wall, a corner and a shut airlock with no key held, and measures the gap to the wall. Then presses
/// a key along the wall, away from it or both, while closing the gap, right after touching the wall and at rest for
/// comparison. Rule 0 turns the closing off (GLOB_tgdrift_no_close). tgdrift.py checks the results.
/datum/odround_extra/drift/proc/run_zgclose(client/C, mob/living/carbon/human/M)
#ifdef OPENDREAM_SPACE_DRIFT
	__odround_zg_pick(C, TRUE)
	var/list/b = find_block(z0, 26, 14)
	if(!b)
		log_line("FAIL no clear block for zgclose")
		return
	var/bx = b[1]
	var/by = b[2]
	for(var/x in bx + 1 to bx + 20)
		var/turf/T = locate(x, by + 7, z0)
		if(x == bx + 16)
			new /obj/machinery/door/airlock/public/glass(T)
		else
			T.ChangeTurf(/turf/closed/wall/r_wall)
	for(var/y in by + 1 to by + 6)
		var/turf/T = locate(bx + 21, y, z0)
		T.ChangeTurf(/turf/closed/wall/r_wall)
	log_line("zgclose area wall=[by + 7] speed=[10 / M.cached_multiplicative_slowdown] tick=[world.tick_lag]")
	for(var/rule in 0 to 1)
		GLOB_tgdrift_no_close = !rule
		for(var/list/part in list(list("straight", bx + 5, 0.3, 0, 1), list("straight, fast", bx + 5, -0.3, 0, 5),
			list("at an angle", bx + 5, 0.3, 45, 1), list("at a flat angle", bx + 5, 0, 70, 5), list("shut airlock", bx + 16, 0.2, 0, 1),
			list("half over the airlock", bx + 15, 0.4, 0, 1)))
			zgclose_start(M, locate(part[2], by + 5, z0), part[3], part[4], part[5])
			var/list/path = list()
			for(var/k in 1 to 40)
				sleep(world.tick_lag)
				var/list/p = place(M)
				path += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
			log_line("zgclose drift rule=[rule] part=[part[1]] handler=[!!M.drift_handler] path=[jointext(path, " ")]")
		var/obj/machinery/door/door = locate() in locate(bx + 16, by + 7, z0)
		log_line("zgclose door rule=[rule] density=[door?.density]")
		for(var/pick in list(TRUE, FALSE))
			__odround_zg_pick(C, pick)
			for(var/key in list(EAST, SOUTH, SOUTHEAST))
				for(var/from in list("touch", "closing", "rest"))
					zgclose_key(C, M, locate(bx + 5, by + 5, z0), by + 6, rule, pick, key, from)
		__odround_zg_pick(C, TRUE)
	GLOB_tgdrift_no_close = FALSE

/datum/odround_extra/drift/proc/zgclose_start(mob/living/M, turf/T, ox, angle, force)
	QDEL_NULL(M.drift_handler)
	M.forceMove(get_step(T, SOUTH))
	M.forceMove(T)
	sleep(12)
	od_drift(M, ox * 10 / world.tick_lag, 0, 1)
	sleep(world.tick_lag)
	od_drift_stop(M, 0, 1)
	sleep(world.tick_lag * 5)
	M.newtonian_move(angle, instant = TRUE, drift_force = force)

/// Presses a key when the drift touches the wall, while it still closes the gap, or a second after it ended
/datum/odround_extra/drift/proc/zgclose_key(client/C, mob/living/carbon/human/M, turf/T, contact, rule, pick, key, from)
	zgclose_start(M, T, 0.3, 0, 1)
	var/last = 0
	for(var/k in 1 to 60)
		var/list/p = place(M)
		if(from == "closing" ? M.y == contact : from == "touch" && (p[2] >= contact - 0.001 || (M.y == contact && p[2] == last)))
			break
		last = p[2]
		sleep(world.tick_lag)
	if(from == "rest")
		sleep(10)
	var/list/path = list()
	var/list/s = place(M)
	path += "[round(s[1], 0.001)],[round(s[2], 0.001)]"
	C.intended_direction = key
	for(var/k in 1 to 6)
		sleep(world.tick_lag)
		var/list/p = place(M)
		path += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
	C.intended_direction = NONE
	sleep(world.tick_lag * 3)
	log_line("zgclose key rule=[rule] pick=[pick] key=[key] from=[from] path=[jointext(path, " ")]")

/mob/od_drift_meets_wall(datum/drift_handler/handler)
	return GLOB_tgdrift_no_close ? FALSE : ..()
#endif

var/GLOB_tgdrift_no_close = FALSE

/// A key held `ticks` ticks from T's centre (null: from where it is); the place each tick: list(x, y, loc x, loc y)
/datum/odround_extra/drift/proc/pt3_walk(client/C, mob/living/carbon/human/M, turf/T, dir, ticks)
	if(T)
		to_centre(M, T)
		sleep(6)
	var/list/path = list()
	C.intended_direction = dir
	for(var/k in 1 to ticks)
		sleep(world.tick_lag)
		var/list/p = place(M)
		path[++path.len] = list(p[1], p[2], M.x, M.y)
	C.intended_direction = NONE
	sleep(4)
	return path

/datum/odround_extra/drift/proc/pt3_text(list/path)
	var/list/out = list()
	for(var/list/p in path)
		out += "[round(p[1], 0.001)],[round(p[2], 0.001)]"
	return jointext(out, " ")

#undef OD_SPACE_DRIFT_ON
#undef OD_ENGINE_DRIFT

/// A mob whose moves after a jetpack let go are logged (a stray step back after its stop: it was the air of a plating
/// strip pushing it, atmos high pressure movement; the strips are airless now)
var/mob/GLOB_tgdrift_watch

/mob/living/carbon/human/Moved(atom/old_loc, movement_dir, forced, list/old_locs, momentum_change = TRUE)
	. = ..()
	if(GLOB_tgdrift_watch == src)
		world.log << "ODDRIFT watch move [old_loc?.x] -> [x] dir [movement_dir] forced [forced] inertia [inertia_moving] handler [!!drift_handler] t=[world.time]"
