// OpenDream only (golden by hand; SS14 grids stage 4, the user's Q2 b): with dock_merge = 0 a dock holds the ship as
// its own grid. Its turfs keep x, y, z; the host level under it is not touched; each place in the world is one turf, so
// a mob walks from the station door into the ship door and back, get_dist and view() cross the seam. A ship not
// turned to match the dock is refused ("too turned"); a quarter-turn dock keeps the ship drawn turned (angle 90, no
// re-lay: dirs unchanged, no on_rotate()). undock() is instant; release() lands it into the host level as before.

/world
	maxx = 40
	maxy = 40
	turf = /turf/space
	fps = 20

/turf/space
/turf/station
/turf/stationdoor
/turf/shipfloor
/turf/shipdoor

/obj/var/anchored = 0 // As SS13 code has it
/obj/crate
/mob/walker

/datum/od_grid/held
	dock_merge = 0
	var/rotations = 0
	var/docks = 0

/datum/od_grid/held/on_rotate(quarter_turns)
	rotations++

/datum/od_grid/held/on_dock()
	docks++

/proc/t2(turf/T)
	return T ? "[T.x],[T.y],[T.z]" : "null"

/proc/regress_run()
	for(var/turf/T in block(locate(3, 18, 1), locate(14, 26, 1)))
		new /turf/station(T)
	var/turf/stationdoor/H = new(locate(15, 22, 1))
	var/list/members = list()
	for(var/turf/T in block(locate(20, 20, 1), locate(24, 24, 1)))
		members += new /turf/shipfloor(T)
	var/turf/shipdoor/P = new(locate(20, 22, 1))
	P.dir = WEST
	var/obj/crate/C = new(locate(21, 22, 1))
	var/datum/od_grid/held/G = new(locate(20, 20, 1), locate(24, 24, 1), members)
	G.undock()
	var/z = G.ship_z
	G.place(30, 30, 0)
	var/obj/crate/litter = new(locate(18, 21, 1)) // Loose in space where the ship will sit
	// Anchored (a game's dock marker, as tg's stationary docking port) and a ghost: they stay on the host turf
	var/obj/marker = new(locate(17, 22, 1))
	marker.anchored = 1
	var/mob/ghost = new(locate(18, 23, 1))
	ghost.od_hull_pass = 1

	// Dock square at the station door
	regress_log("dock", G.dock(P, WEST, H, EAST, TRUE))
	regress_log("litter under the hull", t2(litter.loc))
	regress_log("anchored and ghost stay under", "[t2(marker.loc)] [t2(ghost.loc)]")
	regress_log("held", "[G.docked] [G.ship_z == z] [G.angle] [G.docks] [G.docked_to == H]")
	regress_log("port keeps its place", t2(P))
	var/turf/under = locate(16, 22, 1)
	regress_log("host under the port", "[under.type]")
	regress_log("world turf there", locate_world(16, 22, 1) == P)

	// Walk from the station into the ship and back
	var/mob/walker/M = new(locate(14, 22, 1))
	M.Move(get_step(M, EAST))
	regress_log("on the station door", t2(M.loc))
	regress_log("dist to the ship door", get_dist(M, P))
	regress_log("crate in view", (C in view(6, M)))
	regress_log("crate in range", (C in range(6, M)))
	regress_log("step into the ship", "[t2(get_step(M, EAST))] [M.Move(get_step(M, EAST))] [t2(M.loc)]")
	regress_log("step back out", "[M.Move(get_step(M, WEST))] [t2(M.loc)]")
	M.loc = locate(10, 22, 1)

	// Not turned to match: refused
	regress_log("undock", "[G.undock()] [G.docked] [G.angle] [t2(P)]")
	G.place(17.53, 23.29, 40)
	regress_log("turned 40", "[G.can_dock(P, WEST, H, EAST)] [G.dock_reason]")

	// A quarter-turn dock: drawn turned, nothing re-laid
	var/turf/H2 = locate(30, 10, 1)
	regress_log("dock turned", G.dock(P, WEST, H2, NORTH, TRUE))
	regress_log("turned held", "[G.docked] [G.angle] [P.dir] [G.rotations] [t2(P)] [t2(C.loc)]")
	regress_log("world turf at the port", locate_world(30, 11, 1) == P)

	// A second ship may not dock onto a held one
	var/turf/shipfloor/Q = new(locate(35, 35, 1))
	var/datum/od_grid/held/G3 = new(Q, Q, list(Q))
	G3.undock()
	regress_log("second ship on the held one", "[G3.dock(Q, WEST, H2, NORTH, TRUE)] [G3.dock_reason]")

	// release(): lands into the host level as before
	regress_log("release", G.release())
	regress_log("landed", "[P.z] [C.z]")
