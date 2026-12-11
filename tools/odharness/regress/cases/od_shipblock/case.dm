// OpenDream only (SHUTTLE-16, golden by hand): whether a flying hull may be over a turf is the TURF's var
// od_ship_block (the user: "ensure shuttle fly-over possibility is a var or flag on the turf"): 1 blocks, 0 is free,
// null leaves it to the ship's rule. A 5x3 ship flies north at 4 t/s across rows of turfs: a free type with the var
// set on one turf of the row stops it; a floor type that blocks by default is flown over where the var is cleared;
// a var set at run time ahead of the moving ship stops it; a new turf type (ChangeTurf) takes that type's value.

/world
	maxx = 60
	maxy = 60
	turf = /turf/space
	fps = 40

/turf/space
/turf/ground // A planet ground: free (no var)
/turf/floor
	od_ship_block = 1 // Built floor: blocks by type
/turf/hull

#define SX 3
#define SY 3

var/datum/od_grid/ship

/proc/fly(x, y)
	ship.set_input()
	ship.place(x, y, 0)
	ship.set_velocity(0, 4)
	sleep(world.tick_lag * 40) // A second: 4 tiles if nothing stops it
	var/got = ship.y
	ship.set_velocity()
	return round((got - y) * 10) / 10

/proc/row(x0, x1, y, type)
	for(var/x in x0 to x1)
		new type(locate(x, y, 1))

/proc/regress_run()
	for(var/turf/T in block(locate(SX, SY, 1), locate(SX + 4, SY + 2, 1)))
		new /turf/hull(T)
	ship = new /datum/od_grid(locate(SX, SY, 1), locate(SX + 4, SY + 2, 1))
	ship.undock()
	ship.damping = 0
	ship.no_fly_over = list() // The ship's own rule: all free

	// A row of planet ground at y 20 (x 8-16): free; one of its turfs with od_ship_block = 1: stops the hull
	row(8, 16, 20, /turf/ground)
	regress_log("ground row", "passed [fly(12, 16) > 3]")
	var/turf/G = locate(12, 20, 1)
	G.od_ship_block = 1
	regress_log("ground, one turf set", "passed [fly(12, 16) > 3] var [G.od_ship_block]")

	// A row of floor at y 20 (x 28-36): blocks by type; the 7 turfs under the path cleared: flown over
	row(28, 36, 20, /turf/floor)
	regress_log("floor row", "passed [fly(32, 16) > 3]")
	for(var/x in 29 to 35)
		var/turf/F = locate(x, 20, 1)
		F.od_ship_block = 0
	regress_log("floor, path cleared", "passed [fly(32, 16) > 3]")

	// At run time: free ground ahead, set while the ship flies at it
	row(44, 52, 20, /turf/ground)
	ship.set_input()
	ship.place(48, 16, 0)
	ship.set_velocity(0, 4)
	sleep(world.tick_lag * 4)
	for(var/x in 44 to 52)
		var/turf/R = locate(x, 20, 1)
		R.od_ship_block = 1
	sleep(world.tick_lag * 36)
	var/run_y = ship.y
	ship.set_velocity()
	regress_log("set at run time", "stopped [run_y < 18.6]")

	// ChangeTurf: a ground turf with the var set to 0 becomes a floor: the floor type's value
	var/turf/C = locate(5, 40, 1)
	new /turf/ground(C)
	C.od_ship_block = 0
	new /turf/floor(C)
	regress_log("change turf", "[C.od_ship_block]")
