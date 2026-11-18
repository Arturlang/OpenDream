// TGMC debug spawn: view(3, turf) next to opaque walls, and free[1] on an empty list.
// OD gave null for the out-of-range index, where BYOND raises a runtime.
/turf/wall
	opacity = 1
	density = 1

/obj/thing

/proc/regress_run()
	// Wall row at y = 7, so the tiles above it are hidden from (5,5)
	for(var/x in 1 to 10)
		new /turf/wall(locate(x, 7, 1))
	new /obj/thing(locate(4, 5, 1))
	var/turf/centre = locate(5, 5, 1)

	var/list/seen = view(3, centre)
	var/turfs = 0
	var/walls = 0
	var/above = 0
	for(var/turf/T in seen)
		turfs++
		if(T.opacity)
			walls++
		if(T.y > 7)
			above++
	regress_log("view turfs", turfs)
	regress_log("view walls", walls)
	regress_log("view above wall", above)
	regress_log("view has obj", (locate(/obj/thing) in seen) ? 1 : 0)
	regress_log("view has centre", (centre in seen) ? 1 : 0)

	var/oturfs = 0
	for(var/turf/T in orange(3, centre))
		oturfs++
	regress_log("orange turfs", oturfs)

	var/free = 0
	for(var/turf/T in view(3, centre))
		if(T != centre && !T.density && !(locate(/obj) in T) && !(locate(/mob) in T))
			free++
	regress_log("free turfs", free)

	var/list/empty = list()
	try
		var/v = empty[1]
		regress_log("empty\[1\]", isnull(v) ? "null" : v)
	catch(var/exception/e)
		regress_log("empty\[1\] error", e.name)
	try
		var/v = empty[length(empty)]
		regress_log("empty\[0\]", isnull(v) ? "null" : v)
	catch(var/exception/e2)
		regress_log("empty\[0\] error", e2.name)

	var/list/one = list("first")
	try
		var/v = one[2]
		regress_log("one\[2\]", isnull(v) ? "null" : v)
	catch(var/exception/e3)
		regress_log("one\[2\] error", e3.name)
	try
		var/v = one[-1]
		regress_log("one\[-1\]", isnull(v) ? "null" : v)
	catch(var/exception/e4)
		regress_log("one\[-1\] error", e4.name)
	try
		one[3] = "third"
		regress_log("one\[3\] set len", one.len)
	catch(var/exception/e5)
		regress_log("one\[3\] set error", e5.name)
	try
		one[0] = "zero"
		regress_log("one\[0\] set len", one.len)
	catch(var/exception/e6)
		regress_log("one\[0\] set error", e6.name)
	regress_log("one after", jointext(one, ","))
	var/list/assoc = list("a" = 1)
	try
		regress_log("assoc\[1\]", assoc[1])
		regress_log("assoc\[\"b\"\]", isnull(assoc["b"]) ? "null" : assoc["b"])
		regress_log("assoc\[2\]", isnull(assoc[2]) ? "null" : assoc[2])
	catch(var/exception/e7)
		regress_log("assoc error", e7.name)
