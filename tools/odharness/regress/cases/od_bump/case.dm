// OpenDream only (SHUTTLE-13, golden by hand): loose things in space in front of a flying hull. The user: "items
// colliding with the ship has very buggy behaviour". A hull pushed them to the first free host turf ahead, up to 8
// tiles, past dense turfs: a thing between the hull and a station wall went through the wall into the room behind.
// Now it never passes a dense turf; at a wall it goes along it. A 5x3 ship flies at a wall row (y 20) at 0, 30 and
// 45 degrees with 7 things in space before it: none ends behind the wall, in a wall or under the hull.

/world
	maxx = 60
	maxy = 60
	turf = /turf/space
	fps = 40

/turf/space
/turf/wall
	density = 1
/turf/floor
/turf/hull
/obj/var/anchored = 0 // As SS13 code has it
/obj/item

#define SX 5
#define SY 5

var/datum/od_grid/ship

/proc/rt(v)
	return round(v + 0.5 + 0.0001)

/proc/under_hull(turf/T)
	var/turf/S = ship.get_ship_turf(T)
	return S && !istype(S, /turf/space)

/proc/regress_run()
	for(var/x in 10 to 50)
		new /turf/wall(locate(x, 20, 1))
		for(var/y in 21 to 23)
			new /turf/floor(locate(x, y, 1))
	for(var/turf/T in block(locate(SX, SY, 1), locate(SX + 4, SY + 2, 1)))
		new /turf/hull(T)
	ship = new /datum/od_grid(locate(SX, SY, 1), locate(SX + 4, SY + 2, 1))
	ship.undock()
	ship.damping = 0
	for(var/a in list(0, 30, 45))
		var/list/things = list()
		ship.set_input()
		ship.place(30, 12, a) // Its long side faces the wall; it flies along its +y
		for(var/s in -3 to 3)
			things += new /obj/item(locate(30 + s, 16, 1))
		ship.set_velocity(-2 * sin(a), 2 * cos(a))
		sleep(world.tick_lag * 200)
		ship.set_velocity()
		var/behind = 0
		var/indense = 0
		var/under = 0
		var/moved = 0
		for(var/obj/item/I in things)
			var/turf/T = I.loc
			if(T.y > 20)
				behind++
			if(T.density)
				indense++
			if(under_hull(T))
				under++
			if(T.y != 16 || abs(T.x - 30) > 3)
				moved++
			del I
		regress_log("wall [a]", "behind [behind] in wall [indense] under hull [under] pushed [moved > 0]")
