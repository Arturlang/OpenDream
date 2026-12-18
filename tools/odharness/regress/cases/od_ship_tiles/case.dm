// OpenDream only (golden by hand): a ship is the turfs the game names, not its box (SS14 grids). An L-shaped ship in
// the box 4,4-8,8 with station turfs in the box's gap; a turf of the ship with od_ship_block 0 (tg's space) is a hole.
// Undock takes only the ship's turfs, the gap's station turfs stay; mass, collision and sight by the hull tiles; the
// hole is not hull (no mass, a step onto it goes to the host); dock and undock swap only the ship's turfs, also turned.

/world
	maxx = 30
	maxy = 30
	turf = /turf/space
	fps = 20

/turf/space
/turf/hole
	od_ship_block = 0 // tg's /turf/open/space: not world.turf's type, but no hull
/turf/shipfloor
/turf/shipwall
	density = 1
/turf/stationwall
	density = 1
	od_ship_block = 1
/turf/stationfloor
	od_ship_block = 1

/obj/litter
/mob/walker

/proc/t2(turf/T)
	return T ? "[T.x],[T.y],[T.z]" : "null"

/proc/regress_run()
	var/list/members = list()
	for(var/x in 4 to 8)
		members += new /turf/shipfloor(locate(x, 4, 1))
	for(var/y in 5 to 8)
		members += new /turf/shipfloor(locate(4, y, 1))
	var/turf/shipwall/port = new(locate(4, 6, 1))
	var/turf/hole/H = new(locate(4, 8, 1))
	var/turf/stationwall/W = new(locate(7, 7, 1))
	var/turf/stationfloor/F = new(locate(6, 8, 1))
	var/obj/litter/L = new(F)
	var/turf/shipfloor/corner = locate(8, 4, 1)

	var/datum/od_grid/G = new(locate(4, 4, 1), locate(8, 8, 1), members)
	G.ss14 = 1 // The SS14 model's hull rules (od_ship_block 0 is not hull)
	regress_log("turfs docked", length(G.turfs))
	regress_log("ship turf of gap docked", t2(G.get_ship_turf(W)))
	regress_log("undock", G.undock())
	regress_log("ship_z", G.ship_z)
	regress_log("turfs flying", length(G.turfs))
	regress_log("station wall stays", "[t2(W)] [W.type] [W == locate(7, 7, 1)]")
	regress_log("station floor stays", "[t2(F)] [t2(L.loc)]")
	regress_log("corner moved", t2(corner))
	var/turf/gap = locate(7, 7, G.ship_z)
	regress_log("gap on ship level", "[gap.type]")
	regress_log("mass", G.mass)
	regress_log("ship turf of gap", t2(G.get_ship_turf(W)))

	// A step from the hull onto the hole goes to the host turf there
	var/mob/walker/M = new(locate(4, 7, G.ship_z))
	var/turf/up = get_step(M, NORTH)
	regress_log("step onto hole", t2(up))
	regress_log("hole stays on ship", t2(H))

	// The host obj in the gap is in view from the station while the ship is over it
	var/mob/walker/V = new(locate(6, 2, 1))
	regress_log("gap litter in view", (L in view(7, V)))
	regress_log("gap litter in range", (L in range(7, V)))

	// The station wall in the gap: the ship flies north and stops at it with its bottom row (outline), not at once
	G.damping = 0
	G.set_velocity(0, 1)
	sleep(world.tick_lag * 20)
	regress_log("north 1 s", round((G.y - 6) * 10) / 10)
	sleep(world.tick_lag * 60)
	G.set_velocity()
	// The bottom row's east end hits the wall at 2 tiles: it stops there, turned by the off-centre hit
	var/d = G.y - 6
	regress_log("north stopped at the wall", d > 1.5 && d < 2.6)
	world.log << "north stopped raw [G.y] [G.x] [G.angle] [G.vel_y]"

	// The hole rebuilt: hull again, mass up
	new /turf/shipfloor(H)
	sleep(world.tick_lag)
	regress_log("mass rebuilt", G.mass)
	new /turf/hole(H)
	sleep(world.tick_lag)
	regress_log("mass hole again", G.mass)

	// Dock where it sat (a quarter turn too): only the ship's turfs come; undock takes only them
	regress_log("dock", G.dock(port, WEST, locate(2, 6, 1), EAST, TRUE))
	regress_log("docked port", t2(port))
	regress_log("station wall after dock", "[t2(W)] [W == locate(7, 7, 1)]")
	regress_log("turfs after dock", length(G.turfs))
	regress_log("undock 2", G.undock())
	regress_log("station wall after undock 2", "[t2(W)] [W == locate(7, 7, 1)]")
	regress_log("dock turned", G.dock(port, WEST, locate(15, 12, 1), NORTH, TRUE))
	var/list/places = list()
	for(var/turf/T as anything in G.turfs)
		places += "[T.x],[T.y]"
	regress_log("turned places", jointext(sortList(places), " "))
	regress_log("station wall after turned dock", "[t2(W)] [W == locate(7, 7, 1)] [W.type]")
	regress_log("undock 3", G.undock())
	regress_log("turfs 3", length(G.turfs))

/proc/sortList(list/L)
	var/list/out = L.Copy()
	for(var/i in 1 to length(out))
		for(var/j in 1 to length(out) - i)
			if(sorttext(out[j], out[j + 1]) < 0)
				out.Swap(j, j + 1)
	return out
