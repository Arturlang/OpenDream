// OpenDream only (golden by hand; SS14 grids stage 3, the user's Q1 a: the tiles are the truth). In flight a floor
// built on the ship's level next to the hull joins the ship (also past its box: the box grows), a destroyed floor
// leaves it and what stood on it goes to the host (not carried), on_tiles_changed() tells the game; a dock takes the
// ship's tiles as they are then (the built ones, not the destroyed one: the host turf there stays the host's).

/world
	maxx = 40
	maxy = 40
	turf = /turf/space
	fps = 20

/turf/space
/turf/shipfloor
/turf/shipwall
	density = 1

/mob/walker

/datum/od_grid/build
	ss14 = 1 // The SS14 model: tiles join and leave in flight
	var/joined = 0
	var/left = 0

/datum/od_grid/build/on_tiles_changed(list/J, list/L)
	joined += length(J)
	left += length(L)

/proc/t2(turf/T)
	return T ? "[T.x],[T.y],[T.z]" : "null"

/proc/regress_run()
	var/list/members = list()
	for(var/turf/T in block(locate(10, 10, 1), locate(14, 14, 1)))
		members += new /turf/shipfloor(T)
	var/turf/shipwall/port = new(locate(10, 12, 1))
	var/datum/od_grid/build/G = new(locate(10, 10, 1), locate(14, 14, 1), members)
	G.undock()
	var/z = G.ship_z
	sleep(world.tick_lag * 2)
	regress_log("start", "[G.mass] [length(G.turfs)] [G.joined] [G.left]")

	// A floor built next to the hull (east of 14,12) joins
	new /turf/shipfloor(locate(15, 12, z))
	sleep(world.tick_lag * 2)
	regress_log("built 15,12", "[G.mass] [length(G.turfs)] [G.joined] [G.left]")
	var/mob/walker/M = new(locate(14, 12, z))
	regress_log("step onto it", t2(get_step(M, EAST)))

	// One more past it, outside the first box
	new /turf/shipfloor(locate(16, 12, z))
	sleep(world.tick_lag * 2)
	regress_log("built 16,12", "[G.mass] [length(G.turfs)] [G.joined]")

	// A floor destroyed under a mob: the tile leaves, the mob goes to the host there
	var/mob/walker/W = new(locate(12, 12, z))
	var/turf/destroyed = locate(12, 12, z)
	new /turf/space(destroyed)
	sleep(world.tick_lag * 2)
	regress_log("destroyed 12,12", "[G.mass] [length(G.turfs)] [G.left] [t2(W.loc)]")

	// Dock where it sat: the built tiles come, the destroyed one does not
	regress_log("dock", G.dock(port, WEST, locate(9, 12, 1), EAST, TRUE))
	regress_log("docked turfs", length(G.turfs))
	var/turf/at_hole = locate(12, 12, 1)
	regress_log("host at the hole", "[at_hole.type] [at_hole == destroyed]")
	var/turf/B1 = locate(15, 12, 1)
	var/turf/B2 = locate(16, 12, 1)
	regress_log("built tiles docked", "[B1.type] [B2.type]")
