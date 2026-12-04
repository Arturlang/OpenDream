// Var reads and writes by name from many types at one site. The interpreter keeps a cache per type.

/datum/vac
	var/v = 1
	var/w = "w"
	var/static/s = 5
	var/const/c = 7
	var/name = "dname"
	var/loc = "dloc"

/datum/vac/child
	v = 2

/datum/vac/child/deep
	var/extra = 3

/datum/vac/proc/touch()
	v = v + 10
	w = "[v]"
	return v

/datum/other
	var/pad1
	var/pad2
	var/v = 100

/atom/var/vac_atom = 4

/obj/vac
	var/plain = 6
	name = "oname"

/mob/vac
	var/plain = 8

/turf/vac_a
	var/tv = "a"

/turf/vac_b
	var/pad
	var/tv = "b"

/area/vac
	var/av = 9

/proc/read_v(datum/D)
	return D:v

/proc/write_v(datum/D, x)
	D:v = x

/proc/read_tv(turf/T)
	return T:tv

/proc/RunTest()
	world.maxx = 1
	world.maxy = 1
	world.maxz = 1

	// One site, several types, the var at different slots
	var/datum/vac/A = new
	var/datum/vac/child/B = new
	var/datum/vac/child/deep/C = new
	var/datum/other/O = new
	for(var/i in 1 to 3)
		ASSERT(read_v(A) == 1)
		ASSERT(read_v(B) == 2)
		ASSERT(read_v(C) == 2)
		ASSERT(read_v(O) == 100)
	write_v(A, 11)
	write_v(O, 111)
	write_v(C, 33)
	ASSERT(read_v(A) == 11 && read_v(B) == 2 && read_v(C) == 33 && read_v(O) == 111)
	ASSERT(O.pad1 == null && O.pad2 == null)
	ASSERT(C.extra == 3)

	// src vars in a proc
	ASSERT(B.touch() == 12)
	ASSERT(B.w == "12")
	ASSERT(B.touch() == 22)

	// static and const
	ASSERT(A.s == 5)
	A.s = 6
	ASSERT(B.s == 6)
	ASSERT(global.vars["s"] == 6)
	var/err = 0
	var/untyped = A
	try
		untyped:c = 8
	catch
		err = 1
	ASSERT(err == 1)
	ASSERT(A.c == 7)

	// Built-in names declared on a datum are plain vars there
	ASSERT(A.name == "dname" && A.loc == "dloc")
	A.loc = "x"
	ASSERT(A.loc == "x")

	// vars[] and the cache see the same storage
	A.vars["v"] = 50
	ASSERT(A.v == 50)
	A.v = 51
	ASSERT(A.vars["v"] == 51)
	ASSERT(initial(A.v) == 1)
	ASSERT(A.type == /datum/vac && A.parent_type == /datum)

	// Atoms: plain vars next to built-in ones
	var/obj/vac/Ob = new
	var/mob/vac/M = new
	ASSERT(Ob.plain == 6 && Ob.vac_atom == 4 && Ob.name == "oname")
	Ob.plain = 60
	Ob.vac_atom = 40
	Ob.name = "renamed"
	ASSERT(Ob.plain == 60 && Ob.vac_atom == 40 && Ob.name == "renamed")
	ASSERT(M.plain == 8)
	M.plain = 80
	M.vac_atom = 41
	ASSERT(M.plain == 80 && M.vac_atom == 41)
	Ob.loc = locate(1, 1, 1)
	ASSERT(Ob.x == 1 && Ob.loc == locate(1, 1, 1))
	Ob.density = 5
	ASSERT(Ob.density == 1)

	// A turf that changes type keeps its place, its vars are the new type's
	var/turf/T = locate(1, 1, 1)
	T = new /turf/vac_a(T)
	ASSERT(read_tv(T) == "a")
	T:tv = "a2"
	ASSERT(read_tv(T) == "a2")
	T = new /turf/vac_b(T)
	ASSERT(read_tv(T) == "b")
	ASSERT(T:pad == null)
	T:tv = "b2"
	ASSERT(read_tv(T) == "b2")
	T.vac_atom = 42
	ASSERT(T.vac_atom == 42)

	var/area/vac/Ar = new
	ASSERT(Ar.av == 9)
	Ar.av = 90
	ASSERT(Ar.av == 90)

	// A deleted object reads as null
	var/datum/vac/D = new
	var/datum/vac/Dref = D
	del(D)
	ASSERT(Dref == null)

	// A var the type does not have is still an error
	err = 0
	try
		O:w = 1
	catch
		err = 1
	ASSERT(err == 1)
