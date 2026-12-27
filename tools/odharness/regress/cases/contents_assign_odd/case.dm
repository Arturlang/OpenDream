// contents = list(...) with things that can't be in it, or that contain it

/proc/names(list/L)
	. = ""
	for(var/atom/A in L)
		. += "[A.name] "
/obj/box
/area/second
/proc/mk(n, l)
	var/obj/O = new(l)
	O.name = n
	return O
/proc/regress_run()
	var/turf/T = locate(1,1,1)
	var/turf/U = locate(2,1,1)
	U.name = "U"
	var/obj/box/B = new(T)
	B.name = "B"
	var/obj/a = mk("a", B)
	var/obj/b = mk("b", B)
	try
		B.contents = list(a, null, b)
	catch(var/exception/ex152)
		regress_log("a null b", "threw")
	regress_log("B", names(B.contents))
	try
		B.contents = list(a, 3, b)
	catch(var/exception/ex154)
		regress_log("a 3 b", "threw")
	regress_log("B", names(B.contents))
	try
		B.contents = list(a, T, b)
	catch(var/exception/ex156)
		regress_log("a T b", "threw")
	regress_log("B", names(B.contents))
	try
		B.contents = list(a, T.loc, b)
	catch(var/exception/ex158)
		regress_log("area", "threw")
	regress_log("B", names(B.contents))
	try
		B.contents = list(a, new /datum, b)
	catch(var/exception/ex160)
		regress_log("datum", "threw")
	regress_log("B", names(B.contents))
	try
		B.contents = list(a, b, a)
	catch(var/exception/ex162)
		regress_log("twice", "threw")
	regress_log("B", names(B.contents))
	try
		B.contents = list(a = 1, b = 2)
	catch(var/exception/ex164)
		regress_log("assoc", "threw")
	regress_log("B", names(B.contents))
	try
		U.contents = list(a, null, b)
	catch(var/exception/ex166)
		regress_log("turf junk", "threw")
	regress_log("U", names(U.contents))
	try
		U.contents = list(a, T, b)
	catch(var/exception/ex168)
		regress_log("turf in turf", "threw")
	regress_log("U", names(U.contents))
	try
		U.contents = "x"
	catch(var/exception/ex170)
		regress_log("turf text", "threw")
	regress_log("U", names(U.contents))
	B.loc = T
	B.contents = list(B)
	regress_log("B.loc", B.loc)
	B.contents = list(a)
	a.contents = list(b)
	try
		b.contents = list(B)
	catch(var/exception/ex177)
		regress_log("loop", "threw")
	regress_log("b", names(b.contents))
	regress_log("B.loc", B.loc)
	try
		B.contents = list(a, b)
	catch(var/exception/ex180)
		regress_log("own holder", "threw")
	regress_log("B", names(B.contents))
	regress_log("b.loc", b.loc)
	var/obj/O = B
	try
		O.contents += U
	catch(var/exception/ex184)
		regress_log("op +=", "threw")
	try
		O.vars["contents"] = null
	catch(var/exception/ex185)
		regress_log("op =null via vars", "threw")
	regress_log("B", names(B.contents))
	try
		new /obj/holds(T)
	catch(var/exception/ex187)
		regress_log("new with contents", "threw")
	for(var/obj/holds/H in T)
		regress_log("H", names(H.contents))
/obj/holds
	New()
		contents = list(new /obj/box, new /obj/box)
