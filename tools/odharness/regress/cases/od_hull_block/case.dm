// OpenDream only (golden by hand): od_hull_pass 2 (a solid crush-proof thing): a moving hull stops at it as at a wall,
// and it stays where it is. od_hull_pass 1 (a non-solid one): the hull passes, it stays. 0: a loose crate is bumped
// ahead. Two ships on their own lanes, the same speed.

/world
	maxx = 60
	maxy = 60
	turf = /turf/space
	fps = 40

/turf/space
/turf/hull
/obj/var/anchored = 0 // As SS13 code has it
/obj/crate
	density = 1
/obj/solid
	density = 1
	od_hull_pass = 2
/obj/effect
	od_hull_pass = 1

/proc/t2(atom/A)
	var/turf/T = A.loc
	return isturf(T) ? "[T.x],[T.y],[T.z]" : "null"

/proc/make_ship(x0, y0)
	for(var/turf/T in block(locate(x0, y0, 1), locate(x0 + 4, y0 + 2, 1)))
		new /turf/hull(T)
	var/datum/od_grid/ship = new(locate(x0, y0, 1), locate(x0 + 4, y0 + 2, 1))
	ship.undock()
	ship.damping = 0
	return ship

/proc/regress_run()
	var/datum/od_grid/a = make_ship(5, 5)
	var/datum/od_grid/b = make_ship(5, 15)
	a.place(10, 30, 0)
	b.place(10, 40, 0)
	var/obj/solid/S = new(locate(30, 30, 1))
	var/obj/effect/E = new(locate(24, 40, 1))
	var/obj/crate/C = new(locate(30, 40, 1))
	a.set_velocity(4, 0)
	b.set_velocity(4, 0)
	sleep(world.tick_lag * 240)
	a.set_velocity()
	b.set_velocity()
	regress_log("blocked ship stopped before it", round(a.x) <= 28)
	regress_log("solid stays", t2(S))
	regress_log("other ship flew on", round(b.x) >= 33)
	regress_log("effect stays", t2(E))
	regress_log("crate bumped", t2(C) != "30,40,1")
