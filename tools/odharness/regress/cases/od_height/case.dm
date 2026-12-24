// OpenDream only (golden by hand): the height of a /datum/od_grid. climb() gets there in its time and calls
// on_height() once; a jump of the var is at once. Under low_height the hull meets what stands on the ground (a dense
// anchored obj stops it, a loose one is bumped out, get_step() boards), above it passes over all that, but a dense
// turf stops it at any height. change_host() keeps x, y and the velocity.

/world
	maxx = 40
	maxy = 40
	maxz = 2
	turf = /turf/ground
	fps = 40

/obj/var/anchored = 0
/turf/ground
/turf/rock
	density = 1
/turf/hull
/obj/tank
	density = 1
	anchored = 1
/obj/crate
	density = 1

/datum/od_grid/test
	low_height = 0.2
	damping = 0
	var/calls = 0
	var/last

/datum/od_grid/test/on_height(at)
	calls++
	last = at

var/datum/od_grid/test/ship

/proc/fly(h, ticks = 60)
	ship.set_velocity()
	ship.place(8, 10, 0)
	ship.height = h
	ship.set_velocity(8, 0, 0)
	sleep(ticks * world.tick_lag)
	. = round(ship.x, 0.5)
	ship.set_velocity()

/proc/regress_run()
	for(var/turf/T in block(locate(3, 3, 1), locate(5, 5, 1)))
		new /turf/hull(T)
	ship = new /datum/od_grid/test(locate(3, 3, 1), locate(5, 5, 1))
	regress_log("docked", "climb [ship.climb(1, 1)] change_host [ship.change_host(2)]")
	ship.undock()

	ship.climb(0.5, 1)
	regress_log("climb", "climbing [ship.climbing]")
	sleep(5)
	regress_log("half way", "[abs(ship.height - 0.25) < 0.05] calls [ship.calls]")
	sleep(7)
	regress_log("there", "[ship.height] climbing [ship.climbing] calls [ship.calls] with [ship.last]")
	ship.climb(0.5, 1)
	sleep(1)
	regress_log("there already", "calls [ship.calls]")
	ship.height = 7
	regress_log("clamped", "[ship.height]")

	// An anchored tank at 16,10, then a loose crate there, then a rock
	var/obj/O = new /obj/tank(locate(16, 10, 1))
	regress_log("tank", "low stops [fly(0.1) < 15] high passes [fly(0.5) > 18]")
	del O
	O = new /obj/crate(locate(16, 10, 1))
	fly(0.5)
	regress_log("crate high", "stays [O.x == 16]")
	fly(0.1)
	regress_log("crate low", "pushed [O.x > 16] [O.z]")
	del O
	new /turf/rock(locate(16, 10, 1))
	regress_log("rock", "low stops [fly(0.1) < 15] high stops [fly(1) < 15]")

	// Boarding from the ground
	ship.place(10, 20, 0)
	var/mob/M = new(locate(12, 20, 1))
	ship.height = 0.1
	var/turf/T = get_step(M, WEST)
	regress_log("board low", "[T.type]")
	ship.height = 0.5
	T = get_step(M, WEST)
	regress_log("board high", "[T.type] [T.x],[T.y],[T.z]")

	ship.set_velocity(2, 0, 0)
	regress_log("change_host", "[ship.change_host(2, 0.3)] host [ship.host_z] height [round(ship.height, 0.1)] vel [ship.vel_x] at [round(ship.x)],[round(ship.y)]")
	regress_log("to a ship's level", "[ship.change_host(ship.ship_z)]")
	ship.set_velocity()
	ship.place(20, 20, 0)
	ship.height = 0
	ship.release()
	regress_log("released", "height [ship.height] [istype(locate(20, 20, 2), /turf/hull)]")
