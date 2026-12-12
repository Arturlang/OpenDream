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
/proc/walk_all(label, turf/T)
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
	regress_log(label, "boarded [boarded] of [tried]")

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
