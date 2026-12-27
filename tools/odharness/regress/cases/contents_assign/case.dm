// Setting contents to null or a list on an obj or mob has to move the things in it

/proc/names(list/L)
	. = ""
	for(var/atom/A in L)
		. += "[A.name] "
/atom/movable/Move(l)
	regress_log("Move", "[src]")
	return ..()
/obj/box
/obj/box/Exit(atom/movable/A)
	regress_log("Exit", "[src] [A]")
	return 0
/obj/box/Exited(atom/movable/A, nl)
	regress_log("Exited", "[src] [A] to [nl]")
/obj/box/Enter(atom/movable/A)
	regress_log("Enter", "[src] [A]")
	return 0
/obj/box/Entered(atom/movable/A, ol)
	regress_log("Entered", "[src] [A] from [ol]")
/turf/Entered(atom/movable/A, ol)
	regress_log("Entered", "turf[x] [A] from [ol]")
/turf/Exited(atom/movable/A, nl)
	regress_log("Exited", "turf[x] [A] to [nl]")
/area/Entered(atom/movable/A)
	regress_log("Entered", "[src] [A]")
/area/Exited(atom/movable/A)
	regress_log("Exited", "[src] [A]")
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
	var/obj/box/C = new(U)
	C.name = "C"
	var/obj/a = mk("a", B)
	var/obj/b = mk("b", B)
	var/obj/c = mk("c", U)
	var/obj/d = mk("d", null)
	regress_log("--", "null")
	try
		B.contents = null
	catch(var/exception/ex50)
		regress_log("null", "threw")
	regress_log("B", names(B.contents))
	regress_log("a.loc", a.loc)
	a.loc = B
	b.loc = B
	regress_log("--", "list")
	try
		B.contents = list(b, c, d)
	catch(var/exception/ex56)
		regress_log("list", "threw")
	regress_log("B", names(B.contents))
	regress_log("a.loc", a.loc)
	regress_log("c.loc", c.loc)
	regress_log("--", "same list")
	try
		B.contents = B.contents
	catch(var/exception/ex61)
		regress_log("same", "threw")
	regress_log("B", names(B.contents))
	regress_log("--", "other's contents")
	try
		C.contents = B.contents
	catch(var/exception/ex64)
		regress_log("other", "threw")
	regress_log("B", names(B.contents))
	regress_log("C", names(C.contents))
	regress_log("--", "single")
	try
		B.contents = a
	catch(var/exception/ex68)
		regress_log("single", "threw")
	regress_log("B", names(B.contents))
	regress_log("C", names(C.contents))
	regress_log("--", "text")
	try
		B.contents = "x"
	catch(var/exception/ex72)
		regress_log("text", "threw")
	regress_log("B", names(B.contents))
	regress_log("--", "number")
	try
		C.contents = 5
	catch(var/exception/ex75)
		regress_log("num", "threw")
	regress_log("C", names(C.contents))
	regress_log("--", "list with junk")
	try
		C.contents = list("x", a, null, 3, a, T, b)
	catch(var/exception/ex78)
		regress_log("junk", "threw")
	regress_log("C", names(C.contents))
	regress_log("a.loc", a.loc)
	regress_log("b.loc", b.loc)
	regress_log("--", "itself")
	try
		C.contents = list(C)
	catch(var/exception/ex83)
		regress_log("itself", "threw")
	regress_log("C", names(C.contents))
	regress_log("C.loc", C.loc)
	regress_log("--", "loop")
	a.contents = null
	try
		C.contents = list(a)
	catch(var/exception/ex88)
		regress_log("loop in", "threw")
	try
		a.contents = list(C)
	catch(var/exception/ex89)
		regress_log("loop", "threw")
	regress_log("a", names(a.contents))
	regress_log("C", names(C.contents))
	regress_log("a.loc", a.loc)
	regress_log("C.loc", C.loc)
	C.loc = U
	regress_log("--", "turf null")
	try
		U.contents = null
	catch(var/exception/ex96)
		regress_log("turf null", "threw")
	regress_log("U", names(U.contents))
	regress_log("C.loc", C.loc)
	regress_log("--", "turf list")
	try
		U.contents = list(C, b)
	catch(var/exception/ex100)
		regress_log("turf list", "threw")
	regress_log("U", names(U.contents))
	regress_log("C.loc", C.loc)
	regress_log("--", "kept list ref")
	var/list/K = B.contents
	B.contents = list(b, d)
	regress_log("K", names(K))
	regress_log("same ref", K == B.contents)
	regress_log("--", "mob")
	var/mob/M = new(T)
	M.name = "M"
	M.contents = list(b)
	regress_log("M", names(M.contents))
	M.contents = null
	regress_log("M", names(M.contents))
	regress_log("b.loc", b.loc)
	regress_log("--", "vars")
	try
		M.vars["contents"] = list(b)
	catch(var/exception/ex117)
		regress_log("vars", "threw")
	regress_log("M", names(M.contents))
	regress_log("--", "order")
	B.contents = list(d, b, a, c)
	regress_log("B", names(B.contents))
	B.contents = list(c, a)
	regress_log("B", names(B.contents))
	B.contents = list(b, a, c, d)
	regress_log("B", names(B.contents))
	regress_log("--", "world")
	regress_log("world n", world.contents.len > 0)
