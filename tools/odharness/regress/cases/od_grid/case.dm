// OpenDream only: /datum/od_grid, a shuttle grid (stage 3). The golden is written by hand: BYOND has no such type.
// A 3x3 ship is made from host turfs (3,3)-(5,5), docked in place (stage 4); undock() takes the turfs (the same
// objects) with their vars, areas and contents to the ship level, the host cells get world.turf and world.area. Then
// pose reads, turf lookups at 0, 90 and 30 degrees, flight from set_velocity and
// set_input, the brake, the host edge hook, read-only vars, landing with release() at a quarter turn, a second ship
// on the freed level, and del.

/turf/shipfloor
	var/mark = 0

/area/ship

/obj/box
	var/note = "box"

/mob/pilot

/datum/od_grid/test
	var/edge_calls = 0

/datum/od_grid/test/on_out_of_bounds()
	edge_calls++

/proc/t(x, y, z)
	var/turf/T = locate(x, y, z)
	return T ? "[T.x],[T.y],[T.z]" : "null"

/proc/near(a, b, tol)
	return abs(a - b) <= tol ? "ok" : "[a] not [b]"

/proc/regress_run()
	var/area/ship/S = new
	for(var/turf/T in block(locate(3, 3, 1), locate(5, 5, 1)))
		var/turf/shipfloor/F = new /turf/shipfloor(T)
		F.mark = F.x * 10 + F.y
		S.contents += F
	var/obj/box/box = new(locate(4, 3, 1))
	box.note = "moved"
	var/mob/pilot/pilot = new(locate(5, 5, 1))

	var/datum/od_grid/test/G = new(locate(3, 3, 1), locate(5, 5, 1))
	// Made docked in place (stage 4): nothing moves until undock()
	regress_log("made docked", "[G.docked] [G.ship_z] [world.maxz] [locate(4, 3, 1):type] [G.x] [G.y]")
	regress_log("undock", G.undock())
	regress_log("ship_z", G.ship_z)
	regress_log("host_z", G.host_z)
	regress_log("maxz", world.maxz)
	regress_log("pose", "[G.x] [G.y] [G.angle] [G.vel_x] [G.vel_y] [G.angular_velocity]")
	regress_log("turfs", length(G.turfs))
	regress_log("host cell", "[locate(4, 3, 1):type] [locate(4, 3, 1):loc:type]")
	var/turf/shipfloor/F = locate(4, 3, 2)
	regress_log("ship turf", "[F.type] [F.mark] [F.loc.type]")
	regress_log("box", "[box.loc == F] [box.note]")
	regress_log("pilot", "[pilot.x],[pilot.y],[pilot.z]")
	regress_log("tuning", "[G.thrust] [G.turn_thrust] [G.max_speed] [round(G.max_turn)] [G.damping] [G.brake_factor]")

	// Turf lookups. Angle 0, in place: same x, y.
	regress_log("host of 3,3", t2(G.get_host_turf(locate(3, 3, 2))))
	regress_log("ship of 5,4", t2(G.get_ship_turf(locate(5, 4, 1))))
	regress_log("ship of 8,8", t2(G.get_ship_turf(locate(8, 8, 1))))
	regress_log("host of host turf", t2(G.get_host_turf(locate(5, 4, 1))))
	G.place(4, 4, 90)
	regress_log("90 host of 5,4", t2(G.get_host_turf(locate(5, 4, 2))))
	regress_log("90 host of 5,5", t2(G.get_host_turf(locate(5, 5, 2))))
	regress_log("90 ship of 3,5", t2(G.get_ship_turf(locate(3, 5, 1))))
	G.place(4, 4, 30)
	regress_log("30 host of 5,5", t2(G.get_host_turf(locate(5, 5, 2))))
	regress_log("30 host of 5,3", t2(G.get_host_turf(locate(5, 3, 2))))
	regress_log("30 ship of 3,5", t2(G.get_ship_turf(locate(3, 5, 1))))
	G.place(7, 7, -90)
	regress_log("place -90", "[G.x] [G.y] [G.angle]")
	G.place(7, 7)
	regress_log("0 host of 3,3", t2(G.get_host_turf(locate(3, 3, 2))))

	// Flight. 10 ticks a second.
	G.damping = 0
	G.place(4, 4)
	G.set_velocity(1, 0, 0)
	sleep(10)
	regress_log("drift 1s", "[near(G.x, 5, 0.15)] [G.y] [G.vel_x]")
	G.place(7, 5, 90) // Room to the west: the 3x3 ship goes about 2.2 tiles
	G.set_input(1)
	sleep(10)
	regress_log("forward at 90", "[near(G.vel_x, -G.thrust, 0.5)] [near(G.vel_y, 0, 0.001)] [G.x < 7]")
	G.set_input(brake = 1)
	sleep(20)
	regress_log("braked", "[G.speed] [G.angular_velocity]")
	G.set_input(turn = 1)
	sleep(5)
	regress_log("turn", "[G.angular_velocity > 0] [G.angle > 90]")
	G.set_input(brake = 1)
	sleep(20)
	G.set_input()
	regress_log("turn braked", G.angular_velocity)

	// Host edge (stage 6): the ship's east face stops at the host's edge (10.5), it bounces back at a tenth of its
	// speed, the hook runs once
	G.edge_calls = 0
	G.place(6, 5, 0)
	G.set_velocity(10, 0, 0)
	sleep(5)
	regress_log("edge", "[near(G.x, 8.8, 0.15)] [near(G.vel_x, -1, 0.05)] [G.edge_calls]")
	G.set_velocity(0, 0, 0)

	// Read-only vars
	try
		G.x = 3
		regress_log("set x", "allowed")
	catch(var/exception/e)
		regress_log("set x", "error")

	// Land at 88 degrees: a quarter turn, pivot at 6,6. Ship x,y -> host 12 - y, x
	G.place(6, 6, 88)
	regress_log("release", G.release())
	regress_log("after release", "[G.ship_z] [length(G.turfs)]")
	var/turf/shipfloor/L = locate(6, 7, 1)
	regress_log("landed 6,7", "[L.type] [L.mark] [L.loc.type]")
	L = locate(7, 5, 1)
	regress_log("landed 7,5", "[L.type] [L.mark]")
	regress_log("box landed", "[box.x],[box.y],[box.z] [box.note]")
	regress_log("pilot landed", "[pilot.x],[pilot.y],[pilot.z]")
	// A ship level is sized to its ship: once landed it holds only the host cells the ship covered
	var/turf/left = locate(4, 3, 2)
	regress_log("ship level", left ? "[left.type]" : "none")

	// A second ship takes the freed level; del lands it
	var/datum/od_grid/G2 = new(locate(6, 6, 1), locate(7, 7, 1))
	G2.undock()
	regress_log("second ship_z", "[G2.ship_z] [world.maxz]")
	G2.place(G2.x + 1, G2.y, 0)
	del G2
	L = locate(7, 7, 1)
	regress_log("del landed", "[L.type] [L.mark] [locate(6, 6, 1):type]")

	// Off the host it does not land
	var/datum/od_grid/G3 = new(locate(1, 1, 1), locate(2, 2, 1))
	G3.undock()
	G3.place(1.5, 1.5, 180)
	G3.place(0, 0, 0)
	regress_log("land off host", "[G3.x] [G3.y] [G3.release()]")

/proc/t2(turf/T)
	return T ? "[T.x],[T.y],[T.z]" : "null"
