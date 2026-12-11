// OpenDream only (PHYS-2 stage 3, golden by hand): a thing that steps off a moving ship and starts a drift in the
// same tick keeps the hull's velocity at that place: it floats beside the ship, it is not carried. A 5x3 ship (pivot
// local 7,6) flies at 1 t/s east at 0 and 90 degrees, then turns at 20 degrees a second in place. A body on the
// ship's north edge (local 7,7) steps north off the hull and drifts north at 0.5 t/s (as tg's step-off drift).

/world
	maxx = 60
	maxy = 60
	turf = /turf/space
	fps = 20

/turf/space
/turf/hull

/obj/body

var/datum/od_grid/ship

/proc/r1(v)
	return round(v, 0.1)

/proc/off_ship(label)
	var/obj/body/B = new(locate(7, 7, ship.ship_z))
	step(B, NORTH)
	od_drift(B, 0, 0.5)
	var/list/i = od_drift_info(B)
	regress_log("[label] start", "vel [r1(i[1])],[r1(i[2])] loc [B.x],[B.y] host [B.z == ship.host_z]")
	sleep(world.tick_lag * 20)
	i = od_drift_info(B)
	regress_log("[label] 1 s", "place [r1(B.x + i[3])],[r1(B.y + i[4])] ship [r1(ship.x)],[r1(ship.y)]")
	del B

/proc/regress_run()
	for(var/turf/T in block(locate(5, 5, 1), locate(9, 7, 1)))
		new /turf/hull(T)
	ship = new /datum/od_grid(locate(5, 5, 1), locate(9, 7, 1))
	ship.undock()
	ship.damping = 0
	for(var/a in list(0, 90))
		ship.place(30, 30, a)
		ship.set_velocity(1, 0)
		sleep(world.tick_lag * 2)
		off_ship("angle [a]")
	ship.place(30, 30, 0)
	ship.set_velocity(0, 0, 20)
	sleep(world.tick_lag * 2)
	off_ship("turning")

	// The hull catches up with a slower drifting body: it is pushed and goes on with the hull, its own drift on top
	ship.set_velocity()
	ship.place(30, 40, 0)
	var/obj/body/H = new(locate(36, 40, 1))
	od_drift(H, 0.5, 0)
	ship.set_velocity(2, 0)
	sleep(world.tick_lag * 60)
	var/list/i = od_drift_info(H)
	regress_log("hull hit", "vel [r1(i[1])],[r1(i[2])] ahead of the hull [H.x > ship.x + 2]")
	del H

	// A body drifts slowly onto the deck of a ship turned 90 degrees and drifting east: it lands and goes on in the
	// ship's frame (south on the host is the ship's west at 90 degrees)
	ship.set_velocity()
	ship.place(30, 50, 90)
	ship.set_velocity(0.5, 0)
	var/obj/body/L = new(locate(30, 56, 1))
	od_drift(L, 0.5, -1)
	sleep(world.tick_lag * 100)
	i = od_drift_info(L)
	regress_log("landing", "on ship [L.z == ship.ship_z] vel [i ? "[r1(i[1])],[r1(i[2])]" : "none"]")
