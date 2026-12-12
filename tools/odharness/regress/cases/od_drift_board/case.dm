// OpenDream only (golden by hand): a body that drifts from space at walk speed (/tg/'s zero-g walk, 6.67 t/s) into a
// still flying ship. Through the open door it boards; into a hull wall it stops outside, never in the wall. Before
// (OpenDream 7a754440): a drift faster than board_max_speed against the hull went on over the host turfs under the
// hull (never boarded, passed under walls). Also: a body put far off a ship's deck and given a drift in the same tick started at its old
// place on the ship (a slide of many tiles).

/world
	maxx = 60
	maxy = 60
	turf = /turf/space
	fps = 20

/turf/space
/turf/floor
/turf/wall
	density = 1

/obj/body
	density = 1

var/datum/od_grid/ship

/proc/dvec(d)
	return list(((d & EAST) ? 1 : 0) - ((d & WEST) ? 1 : 0), ((d & NORTH) ? 1 : 0) - ((d & SOUTH) ? 1 : 0))

/// The host turf beside ship turf T whose step (one of dirs) lands on T, and that step's dir
/proc/outside(turf/T, list/dirs)
	var/turf/dh = ship.get_host_turf(T)
	// block(), not range(): range() of a host turf gives the hull turfs over it
	for(var/turf/H in block(locate(dh.x - 2, dh.y - 2, dh.z), locate(dh.x + 2, dh.y + 2, dh.z)))
		var/turf/over = ship.get_ship_turf(H)
		if(over && !istype(over, /turf/space))
			continue
		for(var/k in dirs)
			if(get_step_world(H, k) == T)
				return list(H, k)

/// Every host turf round the door whose step (8 dirs) lands on it, walked in that way: how many board. At a turned
/// pose a walk along a host row can enter the door's tile where its exact place is over the wall beside the door.
/proc/walk_all(label, turf/T, quiet = FALSE)
	var/turf/dh = ship.get_host_turf(T)
	var/tried = 0
	var/boarded = 0
	for(var/turf/H in block(locate(dh.x - 2, dh.y - 2, dh.z), locate(dh.x + 2, dh.y + 2, dh.z)))
		var/turf/over = ship.get_ship_turf(H)
		if(over && !istype(over, /turf/space))
			continue
		for(var/k in list(NORTH, SOUTH, EAST, WEST, NORTHEAST, NORTHWEST, SOUTHEAST, SOUTHWEST))
			if(get_step_world(H, k) != T)
				continue
			tried++
			var/obj/body/B = new(H)
			var/list/v = dvec(k)
			var/s = 6.67 / sqrt(v[1] * v[1] + v[2] * v[2])
			od_drift(B, v[1] * s, v[2] * s)
			sleep(world.tick_lag * 12)
			if(B.z == ship.ship_z)
				boarded++
			else
				world.log << "NOT BOARDED [label] from [H.x],[H.y] k [k] at [B.x],[B.y]"
			del B
	if(quiet)
		world.log << "[label]: boarded [boarded] of [tried]"
	else
		regress_log(label, "boarded [boarded] of [tried]")
	return tried - boarded

/proc/lane(offset, speed)
	if(abs(offset) < 0.005)
		return 0
	return (offset > 0 ? -1 : 1) * min(speed * 0.5, abs(offset) * 20)

/// As /tg/'s zero-g walk: a straight key at walk speed, each tick a lane across it to the row of the turf its step
/// gives (the door's row on the hull, at most 0.45 tile off its own row). From each host turf round the door whose
/// straight step lands on it: how many board.
/proc/walk_lanes(label, turf/T)
	var/turf/dh = ship.get_host_turf(T)
	var/tried = 0
	var/boarded = 0
	for(var/turf/H in block(locate(dh.x - 2, dh.y - 2, dh.z), locate(dh.x + 2, dh.y + 2, dh.z)))
		var/turf/over = ship.get_ship_turf(H)
		if(over && !istype(over, /turf/space))
			continue
		for(var/k in list(NORTH, SOUTH, EAST, WEST))
			if(get_step_world(H, k) != T)
				continue
			// (Beside a moving ship only from where it floats with it: a stop to shift it leaves it behind the door)
			for(var/shift in (ship.speed > 0.01 ? list(0) : list(0, 0.2, -0.2)))
				tried++
				if(!walk_aimed(label, H, k, shift))
					world.log << "AIM NOT BOARDED [label] from [H.x],[H.y] k [k] shift [shift]"
				else
					boarded++
	world.log << "[label]: boarded [boarded] of [tried]"
	return tried - boarded

/// One walk from H with key k, first off its tile's middle across the way by shift (a player floats where it
/// floats), then each tick straight at the door's middle (as /tg/'s walk onto a shuttle's hull). TRUE if it boards.
/proc/walk_aimed(label, turf/H, k, shift)
	var/obj/body/B = new(H)
	var/list/v = dvec(k)
	// Beside a moving ship it floats with it: held on and let go (keeps the hull's velocity)
	if(ship.speed > 0.01 && ship.attach(B))
		ship.detach(B)
	if(shift)
		// Slowly, so the stop's run-on adds little
		od_drift(B, v[2] ? shift * 2 : 0, v[1] ? shift * 2 : 0)
		sleep(world.tick_lag * 10)
		od_drift_stop(B)
		sleep(world.tick_lag * 3)
	var/turf/door
	for(var/n in 1 to 14)
		if(B.z == ship.ship_z)
			break
		var/list/i = od_drift_info(B)
		var/vx = v[1] * 6.67
		var/vy = v[2] * 6.67
		// The open hull turf its step gives, kept while it is in reach (a moving ship's wall can come into the step's
		// place): straight at its middle
		var/turf/ahead = get_step(B, k)
		if(ahead && ahead.z != B.z && !ahead.density)
			door = ahead
		var/list/off = door ? get_offset_world(B.loc, door) : null
		if(off && off[1] ** 2 + off[2] ** 2 <= 2.6)
			var/ax = off[1] - (i ? i[3] : 0)
			var/ay = off[2] - (i ? i[4] : 0)
			var/d = sqrt(ax * ax + ay * ay)
			if(d > 0.05)
				vx = ax / d * 6.67
				vy = ay / d * 6.67
		else if(i)
			if(!vx)
				vx = lane(i[3], 6.67)
			if(!vy)
				vy = lane(i[4], 6.67)
		od_drift(B, vx, vy)
		sleep(world.tick_lag)
	. = B.z == ship.ship_z
	del B

/proc/walk_in(label, turf/T, on_hull, list/dirs = list(NORTH, SOUTH, EAST, WEST))
	var/list/o = outside(T, dirs)
	if(!o)
		regress_log(label, "no spot")
		return
	var/turf/H = o[1]
	var/obj/body/B = new(H)
	var/list/v = dvec(o[2])
	var/s = 6.67 / sqrt(v[1] * v[1] + v[2] * v[2])
	od_drift(B, v[1] * s, v[2] * s)
	var/path = ""
	var/into = 0 // Most it went from its tile's centre while still on it (into the wall and back)
	for(var/n in 1 to 20)
		sleep(world.tick_lag)
		path += " [B.z == ship.ship_z ? "s" : "h"][B.x],[B.y]"
		var/list/i = od_drift_info(B)
		if(i && B.loc == H)
			into = max(into, abs(i[3]), abs(i[4]))
	world.log << "PATH [label] from [H.x],[H.y] k [o[2]]:[path]"
	var/turf/at = B.loc
	var/turf/over = at.z == ship.host_z ? ship.get_ship_turf(at) : null
	var/turf/place = at.z == ship.host_z ? at : ship.get_host_turf(at)
	regress_log(label, "on ship [at.z == ship.ship_z] [at.type] under hull [over && !istype(over, /turf/space) ? 1 : 0][on_hull ? "" : " tiles from start [get_dist(place, H) > 1 ? "far" : "near"], into the wall [into > 0.05]"]")
	del B

/proc/regress_run()
	for(var/turf/T in block(locate(5, 5, 1), locate(9, 9, 1)))
		new /turf/wall(T)
	for(var/turf/T in block(locate(6, 6, 1), locate(8, 8, 1)))
		new /turf/floor(T)
	new /turf/floor(locate(7, 9, 1))
	ship = new /datum/od_grid(locate(5, 5, 1), locate(9, 9, 1))
	ship.undock()
	ship.damping = 0
	ship.hold_on_grid = 1
	for(var/a in list(0, 180, 198))
		ship.place(30, 30, a)
		sleep(world.tick_lag * 2)
		var/turf/door = locate(7, 9, ship.ship_z)
		var/turf/wall = locate(9, 7, ship.ship_z)
		walk_in("door [a]", door, TRUE)
		walk_in("wall [a]", wall, FALSE)
		walk_all("door every way [a]", door)

	// Put far off the deck, then a drift in the same tick: it starts at its new loc
	ship.place(30, 30, 180)
	sleep(world.tick_lag * 2)
	var/obj/body/F = new(locate(7, 7, ship.ship_z))
	sleep(world.tick_lag * 2)
	F.loc = locate(50, 50, 1)
	od_drift(F, 0, 1)
	sleep(world.tick_lag)
	var/list/i = od_drift_info(F)
	regress_log("far move then drift", "offset under a tile [i && abs(i[3]) < 1 && abs(i[4]) < 1]")
	del F

	// Odd angles, the door up to half a tile off the host rows: every way round it boards (a walk aims at the opening)
	var/missed = 0
	var/angles = ""
	for(var/a in list(15, 21, 27, 33, 39, 45, 51, 57, 63, 69, 75, 150, 168, 210))
		ship.place(30, 30, a)
		sleep(world.tick_lag * 2)
		var/m = walk_all("odd [a]", locate(7, 9, ship.ship_z), TRUE) + walk_lanes("odd lanes [a]", locate(7, 9, ship.ship_z))
		// The same with the ship drifting (the walker floats with it)
		ship.place(30, 30, a)
		ship.set_velocity(0.45, 0.25)
		sleep(world.tick_lag * 2)
		m += walk_lanes("odd lanes drifting [a]", locate(7, 9, ship.ship_z))
		ship.set_velocity()
		missed += m
		if(m)
			angles += " [a]"
	regress_log("odd angles 15-75 and 150-210", "every way boards [missed == 0][angles]")

	// A walk let go with something to hold (od_drift_stop): how far it runs on (two ticks of travel: the client's
	// look-ahead; see StopTicks), never back
	var/obj/body/R = new(locate(20, 50, 1))
	od_drift(R, 6.67, 0)
	sleep(world.tick_lag * 5)
	i = od_drift_info(R)
	var/at_stop = R.x + i[3]
	od_drift_stop(R)
	var/most = at_stop
	for(var/n in 1 to 10)
		sleep(world.tick_lag)
		i = od_drift_info(R)
		var/p = R.x + (i ? i[3] : 0)
		most = max(most, p)
	i = od_drift_info(R)
	var/rest = R.x + (i ? i[3] : 0)
	world.log << "RUNOUT [most - at_stop] rest [rest - at_stop]"
	regress_log("stop run-out", "[round(most - at_stop, 0.01)] tile, no step back [most - rest < 0.01]")
	del R
