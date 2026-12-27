// Adding and removing movables and turfs in an area's contents

/proc/names(list/L)
	. = ""
	for(var/atom/A in L)
		. += "[A.name] "
/area/second
/area/Entered()
	regress_log("Entered", "area")
/area/Exited()
	regress_log("Exited", "area")
/proc/regress_run()
	var/area/second/A = new
	var/turf/T = locate(2,2,1)
	T.name = "T"
	var/turf/U = locate(3,2,1)
	U.name = "U"
	A.contents = list(T, U)
	var/obj/a = new(T)
	a.name = "a"
	var/obj/b = new(U)
	b.name = "b"
	regress_log("A", names(A.contents))
	try
		A.contents -= a
	catch(var/exception/ex286)
		regress_log("area -= obj", "threw")
	regress_log("A", names(A.contents))
	regress_log("a.loc", a.loc)
	try
		A.contents += a
	catch(var/exception/ex289)
		regress_log("area += obj", "threw")
	regress_log("A", names(A.contents))
	regress_log("a.loc", a.loc)
	try
		A.contents += b
	catch(var/exception/ex292)
		regress_log("area += obj in it", "threw")
	regress_log("b.loc", b.loc)
	try
		A.contents.Cut(2,3)
	catch(var/exception/ex294)
		regress_log("cut obj", "threw")
	regress_log("A", names(A.contents))
	a.loc = T
	b.loc = U
	try
		A.contents.Cut(1,3)
	catch(var/exception/ex298)
		regress_log("cut turf and obj", "threw")
	regress_log("A", names(A.contents))
	regress_log("a.loc", a.loc)
	A.contents += T
	try
		A.contents.len = 1
	catch(var/exception/ex302)
		regress_log("len", "threw")
	regress_log("A", names(A.contents))
	regress_log("a.loc", a.loc)
	try
		A.contents += null
	catch(var/exception/ex305)
		regress_log("area += null", "threw")
	try
		A.contents.Swap(1, 2)
	catch(var/exception/ex306)
		regress_log("area swap", "threw")
	a.loc = T
	a.bound_width = 64
	regress_log("U", names(U.contents))
	regress_log("U n", U.contents.len)
	try
		U.contents -= a
	catch(var/exception/ex311)
		regress_log("cover -=", "threw")
	regress_log("a.loc", a.loc)
	a.loc = T
	U.contents.Cut()
	regress_log("cut a.loc", a.loc)
	a.loc = T
	U.contents = null
	regress_log("null a.loc", a.loc)
	a.loc = T
	U.contents = list(a)
	regress_log("own a.loc", a.loc)
