// OpenDream only (SHUTTLE-16, golden by hand): a flying hull is never over a built floor. The user: "shuttles should
// not be able to fly above floor tiles". A host turf that is not of world.turf's type (or a type in od_grid.fly_over)
// stops the ship as a wall does. A 5x3 ship flies along the edge of a station floor at 0, 30, 45, 90 and 180 degrees
// (its velocity leans 1 t/s into the station), and turns on the spot next to it: points inside the floor tiles are
// never inside a hull tile. Before: the hull went over the floor (hundreds of points). fly_over: natural ground and
// open space are flown over, a built floor still stops it; with fly_over unset the ground stops it. Lattices (anchored
// objs in space) in the path: run_over() is called and the game deletes them.

/obj/var/anchored = 0 // As SS13 code has it
/obj/lattice
	anchored = 1

/datum/od_grid/fly
	var/runs = 0

/datum/od_grid/fly/run_over(atom/movable/M, speed)
	runs++
	if(istype(M, /obj/lattice) && speed > 0)
		del M

/world
	maxx = 60
	maxy = 60
	turf = /turf/space
	fps = 40

/turf/space
/turf/floor
/turf/ground
/turf/openspace
/turf/ground2 // Another planet ground, in no allow list
/turf/hull

#define SX 5
#define SY 5

var/datum/od_grid/ship

/proc/rt(v)
	return round(v + 0.5 + 0.0001)

// Points (a 3x3 grid, 0.4 from the centre) of host turfs of type T in the box that are inside a hull tile now
/proc/overlap(type, x0, y0, x1, y1)
	var/n = 0
	var/c = cos(ship.angle)
	var/s = sin(ship.angle)
	for(var/turf/T in block(locate(x0, y0, 1), locate(x1, y1, 1)))
		if(!istype(T, type))
			continue
		for(var/dx in -1 to 1)
			for(var/dy in -1 to 1)
				var/hx = T.x + dx * 0.4 - ship.x
				var/hy = T.y + dy * 0.4 - ship.y
				var/sx = rt(SX + 2 + hx * c + hy * s)
				var/sy = rt(SY + 1 - hx * s + hy * c)
				if(sx >= SX && sx <= SX + 4 && sy >= SY && sy <= SY + 2)
					n++
	return n

/proc/fly(x, y, a, vx, vy, w, ticks, type, x0, y0, x1, y1)
	ship.set_input()
	ship.place(x, y, a)
	ship.set_velocity(vx, vy, w)
	var/worst = 0
	for(var/i in 1 to ticks)
		sleep(world.tick_lag)
		worst = max(worst, overlap(type, x0, y0, x1, y1))
	var/moved = round(sqrt((ship.x - x) ** 2 + (ship.y - y) ** 2) * 10) / 10
	ship.set_velocity()
	return list(worst, moved)

/proc/regress_run()
	// Station floor x 20-40, y 30-40; ground x 5-15, y 45-55 with built floor x 16-18 beside it; open space x 30-40, y 45-55
	for(var/turf/T in block(locate(20, 30, 1), locate(40, 40, 1)))
		new /turf/floor(T)
	for(var/turf/T in block(locate(5, 45, 1), locate(15, 55, 1)))
		new /turf/ground(T)
	for(var/turf/T in block(locate(16, 45, 1), locate(18, 55, 1)))
		new /turf/floor(T)
	for(var/turf/T in block(locate(30, 45, 1), locate(40, 55, 1)))
		new /turf/openspace(T)
	for(var/turf/T in block(locate(SX, SY, 1), locate(SX + 4, SY + 2, 1)))
		new /turf/hull(T)
	ship = new /datum/od_grid/fly(locate(SX, SY, 1), locate(SX + 4, SY + 2, 1))
	ship.undock()
	ship.damping = 0

	// Along the south edge of the station, leaning in: the hull slides along it, never over it
	for(var/a in list(0, 30, 45, 90, 180))
		var/list/r = fly(12, 26.5, a, 3, 1, 0, 100, /turf/floor, 18, 28, 42, 34)
		regress_log("edge [a]", "over [r[1]] moved [r[2] > 5]")
	// Turning on the spot next to the edge: the long side would sweep into the station
	var/list/r = fly(30, 27.6, 0, 0, 0, 60, 60, /turf/floor, 25, 28, 35, 33)
	regress_log("turn", "over [r[1]] angle [ship.angle < 90]")

	// fly_over unset: the ground (not world.turf) stops it as the floor does
	r = fly(8, 42, 0, 0, 2, 0, 40, /turf/ground, 4, 44, 16, 50)
	regress_log("ground default", "over [r[1]] moved [r[2] < 1.5]")
	// Natural ground and open space in fly_over: flown over; a built floor still stops it
	ship.fly_over = list(/turf/space, /turf/ground, /turf/openspace)
	r = fly(8, 50, 0, 3, 0, 0, 120, /turf/floor, 15, 44, 19, 56)
	regress_log("ground", "over floor [r[1]] stopped by it [ship.x + 2.5 <= 15.51 && ship.x > 11]")
	r = fly(35, 42, 0, 0, 2, 0, 100, /turf/floor, 18, 28, 42, 41)
	regress_log("open space", "over floor [r[1]] moved [r[2] > 4]")
	ship.fly_over = null

	// Lattices in space in the path: run over, deleted by the game's run_over(); the ship does not stop
	for(var/x in 24 to 28)
		new /obj/lattice(locate(x, 12, 1))
	var/datum/od_grid/fly/F = ship
	F.runs = 0
	r = fly(18, 12, 0, 3, 0, 0, 120, /turf/floor, 1, 1, 2, 2)
	var/left = 0
	for(var/obj/lattice/L in block(locate(20, 10, 1), locate(32, 14, 1)))
		left++
	regress_log("lattice", "left [left] run over [F.runs >= 5] moved [r[2] > 7]")

	// get_step(M, 0) is M's own turf, also under a hull (/tg/ get_turf(A) is get_step(A, 0): a port under the hull
	// gave the hull turf and docking said "bad port")
	var/obj/item = new /obj(locate(45, 12, 1))
	ship.set_velocity()
	ship.place(45, 12, 0)
	var/turf/T0 = get_step(item, 0)
	regress_log("get_step 0 under hull", "[T0 == item.loc] [T0.z]")

	// The user: "fly over should mainly prevent you from flying above the station itself, but allow you flying on a
	// planet": no_fly_over lists the built floors; any other turf (here a planet ground in no allow list) is free
	for(var/turf/T in block(locate(45, 20, 1), locate(58, 28, 1)))
		new /turf/ground2(T)
	ship.fly_over = list(/turf/space, /turf/ground, /turf/openspace)
	r = fly(51, 17, 0, 0, 4, 0, 40, /turf/ground2, 44, 19, 59, 29)
	regress_log("ground2 allow list", "moved [r[2] > 3]")
	ship.fly_over = null
	ship.no_fly_over = list(/turf/floor)
	r = fly(51, 17, 0, 0, 4, 0, 40, /turf/floor, 18, 28, 42, 34)
	regress_log("ground2 deny list", "moved [r[2] > 3]")
	for(var/a in list(0, 30, 90, 180))
		r = fly(12, 26.5, a, 6, 1, 0, 40, /turf/floor, 18, 28, 42, 34)
		regress_log("deny edge [a]", "over [r[1]] moved [r[2] > 5]")
	ship.no_fly_over = null
