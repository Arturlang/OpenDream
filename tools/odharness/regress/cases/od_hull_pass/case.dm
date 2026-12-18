// OpenDream only (SHUTTLE-41, golden by hand): the user: "shuttles move around intangible objects like ghosts". A
// moving hull bumped every loose movable out from under it, ghosts and eyes too. Now a movable with od_hull_pass
// (a game sets it on ghosts, camera eyes, incorporeal things) is not bumped, not run over and gets no near_hull();
// a normal mob and a loose item still are. A thing standing on the ship's own turfs still flies with it (as a /tg/
// shuttle move carries what is on its turfs).

/world
	maxx = 60
	maxy = 60
	turf = /turf/space
	fps = 40

/turf/space
/turf/hull
/obj/var/anchored = 0 // As SS13 code has it
/obj/item
/obj/eye
	od_hull_pass = 1
	anchored = 1
/mob/walker
/mob/ghost
	density = 0
	od_hull_pass = 1

/datum/od_grid/pass
	var/list/near = list()
	var/list/run = list()

/datum/od_grid/pass/near_hull(mob/M, speed)
	near[M] = TRUE

/datum/od_grid/pass/run_over(atom/movable/M, speed)
	run[M] = TRUE

/proc/t2(atom/A)
	var/turf/T = A.loc
	return isturf(T) ? "[T.x],[T.y],[T.z]" : "null"

/proc/regress_run()
	for(var/turf/T in block(locate(5, 5, 1), locate(9, 7, 1)))
		new /turf/hull(T)
	var/datum/od_grid/pass/ship = new(locate(5, 5, 1), locate(9, 7, 1))
	ship.undock()
	ship.damping = 0
	var/mob/ghost/rider = new(locate(7, 6, ship.ship_z)) // On board: goes with the ship
	ship.place(10, 30, 0)
	var/mob/ghost/G = new(locate(30, 30, 1))
	var/mob/walker/W = new(locate(30, 31, 1))
	var/obj/item/I = new(locate(30, 29, 1))
	var/obj/eye/E = new(locate(32, 30, 1))
	ship.set_velocity(4, 0) // East along y 30, over all four
	sleep(world.tick_lag * 240)
	ship.set_velocity()
	regress_log("ship", "[round(ship.x)] [round(ship.y)]")
	regress_log("ghost stays", t2(G))
	regress_log("eye stays", "[t2(E)] [!!ship.run[E]]")
	regress_log("ghost no near_hull", !ship.near[G])
	regress_log("walker bumped", t2(W) != "30,31,1")
	regress_log("item bumped", t2(I) != "30,29,1")
	regress_log("rider on board", "[rider.z == ship.ship_z] [t2(rider)]")
