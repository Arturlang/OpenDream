// OpenDream only (SHUTTLE-23, golden by hand): with hold_on_grid a mob that takes hold of a flying hull (attach) goes
// on the ship's level beside the hull: turned and carried with the ship, its moves in the ship's tiles. A move to a
// tile not beside the hull, detach(), a release (landing) or a dense host turf at its place lets go: it goes to the
// host at its place in the world with the hull's velocity there. A 5x3 ship (pivot local 7,6) at 30,30.

/world
	maxx = 60
	maxy = 60
	turf = /turf/space
	fps = 20

/turf/space
/turf/hull
/turf/wall
	density = 1

/mob/holder

/obj/post
	density = 1
	var/anchored = 1 // As /tg/'s (not a built-in var)

/datum/od_grid/hold
	var/let_goes = 0
	var/last_hit = -1

/datum/od_grid/hold/let_go(atom/movable/M)
	let_goes++

/datum/od_grid/hold/bump_movable(atom/movable/M, turf/T, speed)
	last_hit = speed
	..()

var/datum/od_grid/hold/ship

/proc/r1(v)
	return round(v, 0.1)

/proc/where(mob/M)
	var/list/i = od_drift_info(M)
	var/ox = i ? i[3] : 0
	var/oy = i ? i[4] : 0
	var/v = i ? " vel [r1(i[1])],[r1(i[2])]" : ""
	return "[M.z == ship.ship_z ? "ship" : "host"] [r1(M.x + ox)],[r1(M.y + oy)][v] held [(M in ship.attached) ? 1 : 0]"

/proc/regress_run()
	for(var/turf/T in block(locate(5, 5, 1), locate(9, 7, 1)))
		new /turf/hull(T)
	ship = new /datum/od_grid/hold(locate(5, 5, 1), locate(9, 7, 1))
	ship.undock()
	ship.damping = 0
	ship.hold_on_grid = 1
	ship.place(30, 30, 0)

	// Beside the north edge (host 30,32 = local 7,8): on the ship's level there
	var/mob/holder/M = new(locate(30, 32, 1))
	regress_log("attach", "[ship.attach(M)] [where(M)]")

	// The ship turns a quarter: the mob stays at its place in the ship (host 28,30 now)
	ship.set_velocity(0, 0, 30)
	sleep(world.tick_lag * 60)
	ship.set_velocity(0, 0, 0)
	var/turf/H = ship.get_host_turf(M.loc)
	regress_log("turned", "[where(M)] host [H.x],[H.y] angle [round(ship.angle)]")

	// A step along the hull keeps the hold; a move two tiles out lets go
	regress_log("step along", "[step(M, EAST)] [where(M)]")
	M.Move(locate(8, 10, ship.ship_z))
	regress_log("move away", where(M))

	// detach() in flight: it drifts off at the hull's velocity
	ship.place(30, 30, 0)
	M.loc = locate(30, 32, 1)
	ship.set_velocity(1, 0)
	regress_log("attach moving", "[ship.attach(M)] [where(M)]")
	sleep(world.tick_lag * 20)
	regress_log("carried 1 s", "[where(M)] ship [r1(ship.x)]")
	regress_log("detach", "[ship.detach(M)] [where(M)]")
	sleep(world.tick_lag * 20)
	regress_log("drifted 1 s", "[where(M)] ship [r1(ship.x)]")
	// The game's drift (let_go) with no velocity of its own: the hull's velocity stays
	od_drift(M, 0, 0)
	sleep(world.tick_lag * 2)
	regress_log("own drift 0", "[where(M)] let_go [ship.let_goes]")

	// Flown at a wall: the holder's place comes over it first: knocked off (bump_movable) beside the wall
	ship.set_velocity(0, 0)
	ship.place(30, 45, 0)
	new /turf/wall(locate(30, 50, 1))
	M.loc = locate(30, 47, 1)
	ship.attach(M)
	ship.set_velocity(0, 1)
	sleep(world.tick_lag * 50)
	regress_log("wall", "[M.z == ship.host_z ? "host" : "ship"] dense [M.loc.density] y [M.y] held [(M in ship.attached) ? 1 : 0]")

	// The same at a dense anchored thing on the host
	ship.set_velocity(0, 0)
	ship.place(45, 35, 0)
	new /obj/post(locate(48, 41, 1))
	od_drift_stop(M)
	M.loc = locate(48, 37, 1)
	ship.last_hit = -1
	ship.attach(M)
	ship.set_velocity(0, 1)
	sleep(world.tick_lag * 100)
	regress_log("post", "[M.z == ship.host_z ? "host" : "ship"] hit [r1(ship.last_hit)] held [(M in ship.attached) ? 1 : 0]")

	// Another ship's hull comes over its place: knocked off at the speed between them
	ship.set_velocity(0, 0)
	ship.place(20, 15, 0)
	od_drift_stop(M)
	M.loc = locate(20, 17, 1)
	ship.last_hit = -1
	ship.attach(M)
	for(var/turf/T in block(locate(50, 5, 1), locate(52, 5, 1)))
		new /turf/hull(T)
	var/datum/od_grid/other = new(locate(50, 5, 1), locate(52, 5, 1))
	other.undock()
	other.damping = 0
	other.collide = 0
	other.place(20, 21, 0)
	other.set_velocity(0, -1)
	sleep(world.tick_lag * 100)
	regress_log("other ship", "[M.z == ship.host_z ? "host" : "ship"] hit [r1(ship.last_hit)] held [(M in ship.attached) ? 1 : 0]")
	other.set_velocity(0, 0)
	other.place(50, 20, 0)

	// A release (landing) puts the holder on the host where it is
	ship.set_velocity(0, 0)
	ship.place(30, 30, 0)
	M.loc = locate(30, 32, 1)
	ship.attach(M)
	// A wall built at its place in the world (a dock against a station wall): it is put on a free turf beside it
	new /turf/wall(locate(30, 32, 1))
	ship.release()
	regress_log("release", "[M.z] [M.x],[M.y] dense [M.loc.density] held [(M in ship.attached) ? 1 : 0]")
