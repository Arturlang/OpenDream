// tgdrift probe (PHYS-2, tgdrift.py): with tground's round start, after the spawn. In a clear part of space on the
// player's level it makes a 10-tile plating strip with gravity (forced_gravity) and a wall 10 tiles past its end. Each
// film (client.fps 20, 60, 240): the player walks east along the strip (the plain walk), steps off into space (tg's
// drift, force 1), stops with the wall in reach, pushes off it west (a key step, then the drift), lands on the strip
// (gravity: stops where it is) and walks west on it. Keys as SSinput's keyLoop: client.Move() each tick while held.
// Lines "ODDRIFT ..." in world.log; tgdrift.py films the client (probe track eye) and reads them.

#ifdef OPENDREAM_SPACE_DRIFT
#define OD_SPACE_DRIFT_ON 1
#else
#define OD_SPACE_DRIFT_ON 0
#endif

/datum/odround_extra/drift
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

/datum/odround_extra/drift/proc/wait_still(mob/M, time)
	var/until = world.time + time
	while(world.time < until && M.drift_handler)
		sleep(world.tick_lag)

/datum/odround_extra/drift/run(client/C)
	var/mob/living/M = C.mob
	if(!find_space(M.z))
		log_line("FAIL no clear space on z [M.z]")
		return
	for(var/x in x0 + 1 to x0 + 10)
		var/turf/T = locate(x, y0, z0)
		T = T.ChangeTurf(/turf/open/floor/plating)
		T.AddElement(/datum/element/forced_gravity, 1)
	var/turf/wall = locate(x0 + 21, y0, z0)
	wall.ChangeTurf(/turf/closed/wall/r_wall)
	ADD_TRAIT(M, TRAIT_GODMODE, "tgdrift")
	ADD_TRAIT(M, TRAIT_RESISTLOWPRESSURE, "tgdrift")
	ADD_TRAIT(M, TRAIT_RESISTCOLD, "tgdrift")
	ADD_TRAIT(M, TRAIT_NOBREATH, "tgdrift")
	log_line("area x0=[x0] y=[y0] z=[z0] floor [x0 + 1]-[x0 + 10] wall [x0 + 21] define=[OD_SPACE_DRIFT_ON]")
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
	log_line("DONE")

#undef OD_SPACE_DRIFT_ON
