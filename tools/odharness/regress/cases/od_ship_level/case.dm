// OpenDream only (golden by hand): a ship's level is sized to the ship (SS14 grid stage 2), not the map. A 5x5 ship
// on a 40x40 map: its level has turfs only in the ship's box and 3 tiles round it; locate() and block() find none
// outside, get_step() of a turf at the window's edge gives null; world.maxx/maxy stay the map's. A dock elsewhere and an
// undock move the window with the ship (things on board kept). od_new_ship_level() makes an empty level for use_level().

/world
	maxx = 40
	maxy = 40
	turf = /turf/space
	fps = 20

/turf/space
/turf/shipfloor
/turf/shipwall
	density = 1

/obj/crate

/proc/t2(turf/T)
	return T ? "[T.x],[T.y],[T.z]" : "null"

/proc/turfs_on(z)
	return length(block(1, 1, z, world.maxx, world.maxy, z))

/proc/count_turfs()
	var/n = 0
	for(var/turf/T in world)
		n++
	return n

/proc/regress_run()
	for(var/turf/T in block(locate(10, 10, 1), locate(14, 14, 1)))
		new /turf/shipfloor(T)
	var/turf/shipwall/port = new(locate(10, 12, 1))
	var/obj/crate/C = new(locate(12, 12, 1))
	var/datum/od_grid/G = new(locate(10, 10, 1), locate(14, 14, 1))
	G.ss14 = 1 // The SS14 model: a level sized to the ship
	regress_log("undock", G.undock())
	var/z = G.ship_z
	regress_log("maxz maxx maxy", "[world.maxz] [world.maxx] [world.maxy]")
	regress_log("turfs on ship level", turfs_on(z))
	regress_log("turfs in world", count_turfs())
	regress_log("window corner", t2(locate(7, 7, z)))
	regress_log("past the window", "[t2(locate(6, 7, z))] [t2(locate(7, 18, z))] [t2(locate(1, 1, z))]")
	regress_log("block at the edge", length(block(6, 6, z, 8, 8, z)))
	regress_log("block corner to corner", length(block(locate(7, 7, z), locate(17, 17, z))))
	regress_log("step off the window", t2(get_step(locate(7, 7, z), WEST)))
	regress_log("crate", t2(C.loc))

	// Dock far away and fly again: the window goes with the ship
	regress_log("dock far", G.dock(port, WEST, locate(29, 30, 1), EAST, TRUE))
	regress_log("docked crate", t2(C.loc))
	regress_log("ship level while docked", turfs_on(z))
	regress_log("undock far", G.undock())
	regress_log("turfs on ship level far", turfs_on(z))
	regress_log("old window gone", t2(locate(7, 7, z)))
	regress_log("crate far", "[C.loc.z == z] [C.loc.type]")
	regress_log("port far", "[t2(port)] [port.type]")
	var/turf/under = locate(32, 30, 1)
	regress_log("host under the ship back", "[under.type]")
	regress_log("turfs in world far", count_turfs())

	// The game's own empty level (as /tg/ makes it), then a second ship that flies on it
	var/new_z = od_new_ship_level()
	regress_log("new ship level", "[new_z] [world.maxz] [turfs_on(new_z)]")
	for(var/turf/T in block(locate(3, 30, 1), locate(5, 32, 1)))
		new /turf/shipfloor(T)
	var/datum/od_grid/G2 = new(locate(3, 30, 1), locate(5, 32, 1))
	G2.ss14 = 1
	regress_log("use_level", G2.use_level(new_z))
	regress_log("undock 2", G2.undock())
	regress_log("turfs on level 2", turfs_on(new_z))
	var/turf/S2 = locate(4, 31, new_z)
	regress_log("ship 2 turf", "[t2(S2)] [S2?.type]")
