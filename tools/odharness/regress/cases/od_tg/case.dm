// OpenDream only: /datum/od_grid additions for /tg/station (shuttle stage 5). Golden written by hand.
// use_level(z): a ship made docked flies on the game's own level (tg makes it with SSmapping, so its z-level list
// knows it). turn_atoms = 0: a quarter-turn dock leaves dir and pixel offsets to the game (tg's shuttleRotate() calls
// setDir() and more); on_rotate() still comes. get_host_turf() of a turf of the ship's level off the ship: where a
// mob that steps out of the ship in flight is on the host.

/turf/shipfloor
/turf/shipwall
	density = 1
/turf/stationdoor

/obj/arrow
	dir = NORTH
	pixel_x = 4

/datum/od_grid/test
	var/list/rotations = list()

/datum/od_grid/test/on_rotate(quarter_turns)
	rotations += quarter_turns

/proc/t2(turf/T)
	return T ? "[T.x],[T.y],[T.z]" : "null"

/proc/regress_run()
	world.maxz = 3 // 2: the game's own empty level; 3: another level
	for(var/turf/T in block(locate(2, 2, 1), locate(4, 4, 1)))
		new /turf/shipfloor(T)
	var/turf/shipwall/port = new(locate(4, 3, 1))
	port.dir = EAST
	var/obj/arrow/A = new(locate(3, 3, 1))
	new /turf/stationdoor(locate(8, 8, 1))

	var/datum/od_grid/test/G = new(locate(2, 2, 1), locate(4, 4, 1))
	regress_log("turn_atoms default", G.turn_atoms)
	regress_log("use_level host", G.use_level(1))
	regress_log("use_level none", G.use_level(9))
	regress_log("use_level 2", G.use_level(2))
	regress_log("use_level again", G.use_level(3))
	regress_log("undock", G.undock())
	regress_log("ship_z", "[G.ship_z] [world.maxz] [t2(A.loc)]")

	// A turf of the ship's level off the ship: the host turf under it
	regress_log("host of 3,3", t2(G.get_host_turf(locate(3, 3, 2))))
	regress_log("host of 6,3 (off ship)", t2(G.get_host_turf(locate(6, 3, 2))))
	G.place(5, 5, 90)
	regress_log("90 host of 3,3", t2(G.get_host_turf(locate(3, 3, 2))))
	regress_log("90 host of 6,3 (off ship)", t2(G.get_host_turf(locate(6, 3, 2))))
	regress_log("90 host of host turf", t2(G.get_host_turf(locate(6, 3, 1))))

	// A dock at a quarter turn with turn_atoms 0: the layout turns, the atoms keep dir and offsets
	G.turn_atoms = 0
	regress_log("turn_atoms set", G.turn_atoms)
	regress_log("dock", G.dock(port, EAST, locate(8, 8, 1), SOUTH, TRUE))
	regress_log("rotations", jointext(G.rotations, ","))
	regress_log("arrow", "[t2(A.loc)] [A.dir] [A.pixel_x] [A.pixel_y]")
	regress_log("port", "[t2(port)] [port.dir]")

	// The same with turn_atoms 1 (the default): dir and offsets turn
	G.undock()
	G.rotations.Cut()
	G.turn_atoms = 1
	regress_log("dock 2", G.dock(port, EAST, locate(5, 9, 1), SOUTH, TRUE))
	regress_log("rotations 2", jointext(G.rotations, ","))
	regress_log("arrow 2", "[t2(A.loc)] [A.dir] [A.pixel_x] [A.pixel_y]")
	regress_log("ship_z 2", "[G.ship_z] [G.docked]")
