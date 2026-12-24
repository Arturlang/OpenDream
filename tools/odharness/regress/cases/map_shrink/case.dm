// world.maxx or maxy made smaller with a movable on a removed turf threw "Collection was modified". BYOND: row by row,
// each removed turf goes, then what was on it, already at no loc, and what is in those. No Exited() or Move().

/obj/thing
/obj/thing/New(loc, n)
	name = n
	..()
/obj/thing/Del()
	regress_log("Del [name]", "[x],[y] loc=[loc ? "[loc.type]" : "null"]")
	..()
/obj/thing/Move()
	regress_log("Move", name)
	return ..()
/turf/Exited(atom/movable/A)
	regress_log("Exited", "[A.name]")
	..()
/turf/Del()
	regress_log("turf Del", "[x],[y]")
	..()
/mob/guy
/mob/guy/Del()
	regress_log("Del mob", "[x],[y]")
	..()

/proc/T_area()
	var/turf/T = locate(1, 1, 1)
	return T.loc

/proc/say_all(name, list/things)
	for(var/i in 1 to length(things))
		var/atom/movable/A = things[i]
		regress_log("[name] [i]", isnull(A) ? "deleted" : "[A.name] at [A.x],[A.y],[A.z] loc=[A.loc ? "[A.loc.type]" : "null"]")

/proc/regress_run()
	var/list/things = list(new /obj/thing(locate(10, 5, 1), "edge a"), new /obj/thing(locate(10, 5, 1), "edge b"),
		new /obj/thing(locate(5, 5, 1), "inside"), new /mob/guy(locate(10, 5, 1)), new /obj/thing(locate(5, 10, 1), "top"))
	var/obj/thing/bag = new(locate(10, 6, 1), "bag")
	things += bag
	things += new /obj/thing(bag, "in bag")
	var/turf/T = locate(10, 5, 1)
	world.maxx = 8
	regress_log("size", "[world.maxx],[world.maxy]")
	say_all("x", things)
	regress_log("turf ref", isnull(T) ? "null" : "[T.type] [T.x],[T.y],[T.z] [length(T.contents)]")
	regress_log("locate", isnull(locate(10, 5, 1)) ? "null" : "turf")
	world.maxy = 8
	say_all("y", things)
	var/count = 0
	for(var/obj/thing/A in world)
		count++
	regress_log("in world", count)
	var/area/A = T_area()
	count = 0
	for(var/turf/U in A)
		count++
	regress_log("area turfs", "[count] [length(A.contents)]")
	world.maxx = 10
	world.maxy = 10
	regress_log("grown", length(locate(10, 5, 1):contents))
	say_all("grown", things)
