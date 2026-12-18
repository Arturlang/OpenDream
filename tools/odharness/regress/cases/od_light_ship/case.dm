// OpenDream only (PERF-11, engine lighting with ships): od_lumcount() across a flying /datum/od_grid's hull. The ship
// (2,2 to 6,6) has walls round and a hole in its west wall at 2,4; it flies with the hole at host 25,25, at 0 and 33
// degrees. A host lamp 2 tiles out from the hole lights the ship floor just inside it; a host lamp 2 tiles out from the
// east wall leaves the floor behind that wall dark; a ship lamp at 3,4 lights the host 1 tile out from the hole.
// Golden written by hand: lit means over 0.05, dark under 0.01.

/turf/ship
/turf/ship/wall
	density = 1
	opacity = 1

/obj/lamp

var/datum/od_grid/ship
var/obj/lamp/out_lamp
var/obj/lamp/east_lamp
var/obj/lamp/in_lamp

/proc/host_of(x, y)
	return ship.get_host_turf(locate(x, y, ship.ship_z))

/proc/out_of(turf/T, d)
	// The host turf d tiles out from T along the ship's -x, or its +x (d < 0)
	return locate(round(T.x - d * cos(ship.angle) + 0.5), round(T.y - d * sin(ship.angle) + 0.5), 1)

/proc/lamps(o, e, i)
	od_set_light(out_lamp, o ? 5 : 0, o ? 1 : 0, "#FFFFFF")
	od_set_light(east_lamp, e ? 5 : 0, e ? 1 : 0, "#FFFFFF")
	od_set_light(in_lamp, i ? 5 : 0, i ? 1 : 0, "#FFFFFF")
	sleep(1)

/proc/regress_run()
	world.maxx = 40
	world.maxy = 40
	for(var/turf/T in block(locate(2, 2, 1), locate(6, 6, 1)))
		if(T.x == 2 || T.x == 6 || T.y == 2 || T.y == 6)
			new /turf/ship/wall(T)
		else
			new /turf/ship(T)
	new /turf/ship(locate(2, 4, 1))
	in_lamp = new(locate(3, 4, 1))
	out_lamp = new
	east_lamp = new
	ship = new /datum/od_grid(locate(2, 2, 1), locate(6, 6, 1))
	ship.undock()
	for(var/angle in list(0, 33))
		ship.set_input()
		ship.place(20, 20, angle)
		var/turf/hole = host_of(2, 4)
		ship.place(20 + 25 - hole.x, 20 + 25 - hole.y, angle)
		hole = host_of(2, 4)
		out_lamp.loc = out_of(hole, 2)
		east_lamp.loc = out_of(host_of(6, 4), -2)
		var/turf/inside = locate(3, 4, ship.ship_z)
		var/turf/behind = locate(5, 4, ship.ship_z)
		var/turf/host_out = out_of(hole, 1)
		lamps(0, 0, 0)
		regress_log("[angle] none: inside dark", od_lumcount(inside) < 0.01)
		lamps(1, 0, 0)
		regress_log("[angle] host lamp: inside lit", od_lumcount(inside) > 0.05)
		lamps(0, 1, 0)
		regress_log("[angle] host lamp east: behind the wall dark", od_lumcount(behind) < 0.01)
		regress_log("[angle] host lamp east: host by it lit", od_lumcount(east_lamp.loc) > 0.05)
		lamps(0, 0, 1)
		regress_log("[angle] ship lamp: host out of the hole lit", od_lumcount(host_out) > 0.05)
		lamps(0, 0, 0)

	// SHUTTLE-24 stage 4: held at a dock (dock_merge 0) at 0 and 90 degrees, the hole on the host port: the same light
	// across the seam as in flight
	ship.dock_merge = 0
	for(var/angle in list(0, 90))
		ship.set_input()
		ship.place(20, 20, angle)
		var/turf/hole = host_of(2, 4)
		ship.place(20 + 25 - hole.x, 20 + 25 - hole.y, angle)
		hole = host_of(2, 4)
		var/turf/host_port = out_of(hole, 1)
		var/port_dir = get_dir(host_port, hole)
		var/held = ship.dock(locate(2, 4, ship.ship_z), WEST, host_port, port_dir, 1)
		regress_log("held [angle]: docked", "[held] [ship.dock_reason] [ship.angle]")
		hole = host_of(2, 4)
		out_lamp.loc = out_of(hole, 2)
		east_lamp.loc = out_of(host_of(6, 4), -2)
		var/turf/inside = locate(3, 4, ship.ship_z)
		var/turf/behind = locate(5, 4, ship.ship_z)
		var/turf/host_out = out_of(hole, 1)
		lamps(0, 0, 0)
		regress_log("held [angle] none: inside dark", od_lumcount(inside) < 0.01)
		lamps(1, 0, 0)
		regress_log("held [angle] host lamp: inside lit", od_lumcount(inside) > 0.05)
		lamps(0, 1, 0)
		regress_log("held [angle] host lamp east: behind the wall dark", od_lumcount(behind) < 0.01)
		lamps(0, 0, 1)
		regress_log("held [angle] ship lamp: host out of the hole lit", od_lumcount(host_out) > 0.05)
		lamps(0, 0, 0)
		ship.undock()
