"""Order of atoms in contents lists and in the results made from them.

turf, area, obj and mob contents filled in mixed orders and by new(loc), loc =, Move(), contents += and a place
order that is not the creation order; atoms that leave and come back; layers, subtypes, plain /atom/movable;
world contents and typed for-in-world loops; range/orange/view/oview/hearers/viewers order; locate() and typed
for-in on a turf; the order of Cross/Crossed/Uncross/Uncrossed calls over a turf's contents; multi-tile and pixel
moves; a turf that changes type.

Atoms print by name (kind letter + number, for example o1 m2), turfs as T<x>,<y>, areas as A.
"""

HELPERS = r'''/obj/co_o
	name = "o"

/obj/co_o/sub
	name = "s"

/obj/co_o/big
	name = "b"
	bound_width = 64

/mob/co_m
	name = "m"
	density = 0

/atom/movable/co_a
	name = "a"

/turf/co_t
	name = "ct"

var/global/list/co_log = list()
var/global/co_on = 0

/proc/co_L(t)
	if(co_on)
		co_log += t

/obj/co_h
	name = "h"
	Cross(atom/movable/O)
		co_L("[name].Cross([O.name])")
		return ..()
	Crossed(atom/movable/O)
		co_L("[name].Crossed([O.name])")
		..()
	Uncross(atom/movable/O)
		co_L("[name].Uncross([O.name])")
		return ..()
	Uncrossed(atom/movable/O)
		co_L("[name].Uncrossed([O.name])")
		..()

/mob/co_hm
	name = "k"
	density = 0
	Cross(atom/movable/O)
		co_L("[name].Cross([O.name])")
		return ..()
	Crossed(atom/movable/O)
		co_L("[name].Crossed([O.name])")
		..()
	Uncross(atom/movable/O)
		co_L("[name].Uncross([O.name])")
		return ..()
	Uncrossed(atom/movable/O)
		co_L("[name].Uncrossed([O.name])")
		..()

/proc/co_t(x, y)
	return locate(x, y, 1)

/proc/co_kind(c)
	switch(c)
		if("o")
			return /obj/co_o
		if("m")
			return /mob/co_m
		if("a")
			return /atom/movable/co_a
		if("s")
			return /obj/co_o/sub
		if("b")
			return /obj/co_o/big
		if("h")
			return /obj/co_h
		if("k")
			return /mob/co_hm

var/global/co_count = 0

/proc/co_mk(c, loc)
	var/T = co_kind(c)
	var/atom/movable/A = new T(loc)
	co_count++
	A.name = "[c][co_count]"
	parity_track(A)
	return A

/proc/co_named(n)
	for(var/atom/movable/A in parity_tracked)
		if(A.name == n)
			return A

/proc/co_is(x)
	return istype(x, /obj/co_o) || istype(x, /mob/co_m) || istype(x, /atom/movable/co_a) || istype(x, /obj/co_h) || istype(x, /mob/co_hm)

/proc/co_n(x)
	if(isnull(x))
		return "null"
	if(isarea(x))
		return "A"
	if(isturf(x))
		var/turf/T = x
		return "T[T.x],[T.y]"
	if(co_is(x))
		var/atom/movable/M = x
		return M.name
	return "X"

// The names in L, in order: co atoms, turfs and areas; other atoms as X
/proc/co_s(list/L)
	if(!islist(L))
		return "nolist"
	var/list/P = list()
	for(var/x in L)
		P += co_n(x)
	return jointext(P, " ")

// Only co atoms, and turfs with y in y1..y2 and x in x1..x2
/proc/co_sbox(list/L, x1, y1, x2, y2)
	var/list/P = list()
	for(var/x in L)
		if(isturf(x))
			var/turf/T = x
			if(T.x < x1 || T.x > x2 || T.y < y1 || T.y > y2)
				continue
		else if(!co_is(x))
			continue
		P += co_n(x)
	return jointext(P, " ")

// Kind letters of L, as runs: "T200 O3 M1"
/proc/co_rle(list/L)
	var/list/P = list()
	var/last = null
	var/n = 0
	for(var/x in L)
		var/k = "X"
		if(isarea(x))
			k = "A"
		else if(isturf(x))
			k = "T"
		else if(isobj(x))
			k = "O"
		else if(ismob(x))
			k = "M"
		if(k != last)
			if(last)
				P += "[last][n]"
			last = k
			n = 0
		n++
	if(last)
		P += "[last][n]"
	return jointext(P, " ")

/proc/co_reset()
	co_count = 0
	co_log = list()
	co_on = 0

// Puts one atom of each letter of spec into dest, in order. mode: new, loc, move, contents, rev (all made first,
// then put in, in reverse creation order), late (made in reverse order, put in, in spec order)
/proc/co_fill(atom/dest, spec, mode)
	var/list/made = list()
	var/n = length(spec)
	if(mode == "rev" || mode == "late")
		var/list/order = list()
		for(var/i in 1 to n)
			order += copytext(spec, i, i + 1)
		if(mode == "late")
			for(var/i in n to 1 step -1)
				made.Insert(1, co_mk(order[i], null))
			for(var/atom/movable/A in made)
				A.loc = dest
		else
			for(var/i in 1 to n)
				made += co_mk(order[i], null)
			for(var/i in n to 1 step -1)
				var/atom/movable/A = made[i]
				A.loc = dest
		return made
	for(var/i in 1 to n)
		var/c = copytext(spec, i, i + 1)
		var/atom/movable/A
		switch(mode)
			if("new")
				A = co_mk(c, dest)
			if("loc")
				A = co_mk(c, null)
				A.loc = dest
			if("move")
				var/turf/D = dest
				A = co_mk(c, locate(D.x - 1, D.y, D.z))
				A.Move(dest)
			if("contents")
				A = co_mk(c, null)
				dest.contents += A
		made += A
	return made

/proc/co_turf(spec, mode)
	co_reset()
	var/turf/T = co_t(10, 5)
	co_fill(T, spec, mode)
	return co_s(T.contents)

// who leaves T and comes back by how (loc, move, contents, step)
/proc/co_return(spec, who, how)
	co_reset()
	var/turf/T = co_t(10, 5)
	co_fill(T, spec, "new")
	var/atom/movable/A = co_named(who)
	var/turf/E = co_t(11, 5)
	switch(how)
		if("loc")
			A.loc = E
			A.loc = T
		if("move")
			A.Move(E)
			A.Move(T)
		if("contents")
			E.contents += A
			T.contents += A
		if("step")
			step(A, EAST)
			step(A, WEST)
		if("null")
			A.loc = null
			A.loc = T
		if("same")
			A.loc = T
		if("samemove")
			A.Move(T)
		if("inside")
			var/atom/movable/H = co_named("o1")
			A.loc = H
			A.loc = T
	return co_s(T.contents)

/proc/co_layers()
	co_reset()
	var/turf/T = co_t(10, 5)
	var/list/L = co_fill(T, "ooomm", "new")
	var/atom/movable/A = L[1]
	A.layer = 5
	A = L[2]
	A.layer = 1
	A = L[3]
	A.layer = 3
	A = L[4]
	A.layer = 9
	var/r1 = co_s(T.contents)
	var/list/M = co_fill(T, "o", "new")
	A = M[1]
	A.layer = 0.5
	return "[r1] | [co_s(T.contents)]"

/proc/co_del(spec, who)
	co_reset()
	var/turf/T = co_t(10, 5)
	co_fill(T, spec, "new")
	var/atom/movable/D = co_named(who)
	del D
	co_fill(T, "mo", "new")
	return co_s(T.contents)

// Contents of an obj or mob holder on a turf
/proc/co_inner(hc, spec, mode)
	co_reset()
	var/atom/movable/H = co_mk(hc, co_t(10, 5))
	co_fill(H, spec, mode == "move" ? "loc" : mode)
	return co_s(H.contents)

/proc/co_inner_return(hc, spec, who)
	co_reset()
	var/atom/movable/H = co_mk(hc, co_t(10, 5))
	co_fill(H, spec, "new")
	var/atom/movable/A = co_named(who)
	A.loc = co_t(11, 5)
	A.loc = H
	return co_s(H.contents)

// The default area's contents, cut to two rows of turfs and the co atoms
/proc/co_area()
	co_reset()
	co_fill(co_t(5, 2), "mo", "new")
	co_fill(co_t(6, 2), "om", "new")
	co_fill(co_t(5, 1), "mmo", "new")
	var/area/A = co_t(5, 2).loc
	return co_sbox(A.contents, 4, 1, 7, 2)

/proc/co_area_head()
	var/area/A = co_t(1, 1).loc
	var/list/P = list()
	for(var/x in A.contents)
		P += co_n(x)
		if(P.len >= 6)
			break
	return jointext(P, " ")

// world contents and typed loops over world
/proc/co_world(what)
	co_reset()
	co_mk("o", co_t(3, 3))
	co_mk("m", null)
	var/atom/movable/O2 = co_mk("o", null)
	co_mk("m", co_t(3, 3))
	co_mk("o", co_t(4, 3))
	co_mk("a", co_t(4, 3))
	del O2
	co_mk("o", null)
	co_mk("m", co_t(2, 3))
	var/list/P = list()
	switch(what)
		if("movable")
			for(var/atom/movable/A in world)
				if(co_is(A))
					P += A.name
		if("obj")
			for(var/obj/A in world)
				if(co_is(A))
					P += A.name
		if("mob")
			for(var/mob/A in world)
				if(co_is(A))
					P += A.name
		if("contents")
			for(var/x in world.contents)
				if(co_is(x))
					P += co_n(x)
		if("atom")
			for(var/atom/A in world)
				if(co_is(A))
					P += A.name
		if("rle")
			return co_rle(world.contents)
		if("rleatom")
			var/list/L = list()
			for(var/atom/A in world)
				L += A
			return co_rle(L)
		if("turfs")
			for(var/turf/T in world)
				P += co_n(T)
				if(P.len >= 4)
					break
		if("areas")
			for(var/area/A in world)
				P += "[A.type]"
	return jointext(P, " ")

// Atoms near the centre (10,5) for range and view
/proc/co_scene(big)
	co_reset()
	co_fill(co_t(9, 4), "om", "new")
	co_fill(co_t(10, 5), "mo", "new")
	co_fill(co_t(11, 6), "omo", "new")
	co_fill(co_t(10, 6), "m", "new")
	co_fill(co_t(12, 5), "o", "new")
	co_fill(co_t(9, 6), "a", "new")
	if(big)
		co_fill(co_t(8, 5), "b", "new")
		co_fill(co_t(9, 5), "m", "new")

/proc/co_rng(p, d, cen, big)
	co_scene(big)
	var/atom/C = co_t(10, 5)
	if(cen == "mob")
		C = co_named("m3")
	else if(cen == "obj")
		C = co_named("o4")
	var/list/L
	switch(p)
		if("range")
			L = range(d, C)
		if("orange")
			L = orange(d, C)
		if("view")
			L = view(d, C)
		if("oview")
			L = oview(d, C)
		if("hearers")
			L = hearers(d, C)
		if("ohearers")
			L = ohearers(d, C)
		if("viewers")
			L = viewers(d, C)
		if("oviewers")
			L = oviewers(d, C)
	return co_sbox(L, 1, 1, world.maxx, world.maxy)

/proc/co_locate(spec, what)
	co_reset()
	var/turf/T = co_t(10, 5)
	co_fill(T, spec, "new")
	switch(what)
		if("obj")
			return co_n(locate(/obj) in T)
		if("mob")
			return co_n(locate(/mob) in T)
		if("movable")
			return co_n(locate(/atom/movable) in T)
		if("atom")
			return co_n(locate(/atom) in T)
		if("contents")
			return co_n(locate(/atom/movable) in T.contents)
		if("range")
			return co_n(locate(/atom/movable) in range(1, T))
		if("forobj")
			var/list/P = list()
			for(var/obj/O in T)
				P += O.name
			return jointext(P, " ")
		if("formob")
			var/list/P = list()
			for(var/mob/M in T)
				P += M.name
			return jointext(P, " ")
		if("formovable")
			var/list/P = list()
			for(var/atom/movable/M in T)
				P += M.name
			return jointext(P, " ")
		if("index")
			var/list/C = T.contents
			var/atom/movable/F = C[1]
			var/atom/movable/G = C[C.len]
			return "[F.name] [G.name] [C.len] [C.Find(co_named("o1"))] [C.Find(co_named("m2"))]"
		if("copy")
			var/list/C = T.contents.Copy()
			return co_s(C)

// The hook calls when a mover goes into a turf with spec, and out again
/proc/co_cross(spec, mc, how, mode = "new")
	co_reset()
	var/turf/D = co_t(10, 5)
	co_fill(D, spec, mode)
	var/atom/movable/M = co_mk(mc, co_t(9, 5))
	M.name = "mv"
	co_on = 1
	switch(how)
		if("move")
			M.Move(D)
			co_L("|")
			M.Move(co_t(11, 5))
		if("step")
			step(M, EAST)
			co_L("|")
			step(M, EAST)
		if("loc")
			M.loc = D
			co_L("|")
			M.loc = co_t(11, 5)
	co_on = 0
	return jointext(co_log, " ")

// Diagnostic: Crossed order with the ref number of each hook atom (refs differ between engines)
/proc/co_crossref()
	co_reset()
	var/turf/D = co_t(10, 5)
	var/list/made = co_fill(D, "hhhhkkkk", "new")
	var/atom/movable/M = co_mk("o", co_t(9, 5))
	M.name = "mv"
	co_on = 1
	M.Move(D)
	co_on = 0
	var/list/P = list()
	for(var/atom/movable/A in made)
		P += "[A.name]=[copytext("\ref[A]", 4, -1)]"
	return "[jointext(co_log, " ")] / [jointext(P, " ")]"

// A 2-tile obj on (10,5) covers (11,5)
/proc/co_big(before, after)
	co_reset()
	var/turf/E = co_t(11, 5)
	co_fill(E, before, "new")
	co_mk("b", co_t(10, 5))
	co_fill(E, after, "new")
	return "[co_s(co_t(10, 5).contents)] | [co_s(E.contents)]"

// A pixel move: an obj slides 8 px into (11,5), so it is on (10,5) and covers (11,5)
/proc/co_px(how)
	co_reset()
	var/turf/T = co_t(10, 5)
	var/turf/E = co_t(11, 5)
	co_fill(T, "mo", "new")
	co_fill(E, "om", "new")
	var/atom/movable/P = co_mk("o", T)
	co_fill(T, "o", "new")
	switch(how)
		if("stepx")
			P.step_x = 8
		if("move")
			P.Move(T, 0, 8, 0)
		if("cross")
			P.Move(E, 0, -8, 0)
	return "[co_s(T.contents)] | [co_s(E.contents)]"

/proc/co_turfchange()
	co_reset()
	var/turf/T = co_t(10, 5)
	co_fill(T, "omom", "new")
	T = new /turf/co_t(T)
	var/r = co_s(T.contents)
	T = new /turf(T)
	return "[r] | [co_s(T.contents)]"
'''


def build(s):
    s.define("PARITY_MAXX", 20)
    s.define("PARITY_MAXY", 10)
    s.dm(HELPERS)
    specs = ["omomo", "mmoo", "momo", "oamsa", "sosomo", "mao", "mmm", "ooo"]
    for spec in specs:
        for mode in ["new", "loc", "move", "contents", "rev", "late"]:
            s.case("turf", f'co_turf("{spec}", "{mode}")')
    for spec, who in [("omomo", "o1"), ("omomo", "m2"), ("omomo", "o3"), ("omomo", "o5"), ("oooo", "o2"),
                      ("mmmm", "m1"), ("oamsa", "a2")]:
        for how in ["loc", "move", "contents", "step", "null", "same", "samemove", "inside"]:
            if how == "inside" and (who == "o1" or "o" not in spec):
                continue
            s.case("return", f'co_return("{spec}", "{who}", "{how}")')
    s.case("layer", "co_layers()")
    for spec, who in [("omomo", "o1"), ("omomo", "m2"), ("ooo", "o2")]:
        s.case("del", f'co_del("{spec}", "{who}")')
    for hc in ["o", "m"]:
        for spec in ["omomo", "mmoo", "oamsa"]:
            for mode in ["new", "move", "contents", "rev", "late"]:
                s.case("inner", f'co_inner("{hc}", "{spec}", "{mode}")')
        s.case("inner_return", f'co_inner_return("{hc}", "omomo", "o2")')
        s.case("inner_return", f'co_inner_return("{hc}", "omomo", "m3")')
    s.case("area", "co_area()")
    s.case("area", "co_area_head()")
    for what in ["movable", "obj", "mob", "contents", "atom", "rle", "rleatom", "turfs", "areas"]:
        s.case("world", f'co_world("{what}")')
    for p in ["range", "orange", "view", "oview", "hearers", "ohearers", "viewers", "oviewers"]:
        for d in [0, 1, 2]:
            for cen in ["turf", "mob", "obj"]:
                s.case(p, f'co_rng("{p}", {d}, "{cen}", 0)')
        s.case(p, f'co_rng("{p}", 2, "turf", 1)')
    for spec in ["momo", "mo", "amo", "mma", "o"]:
        for what in ["obj", "mob", "movable", "atom", "contents", "range", "forobj", "formob", "formovable",
                     "index", "copy"]:
            if what == "index" and "o" not in spec:
                continue
            s.case("locate", f'co_locate("{spec}", "{what}")')
    for spec in ["hkhk", "kkhh", "hhkk", "khk"]:
        for mc in ["o", "m"]:
            for how in ["move", "step", "loc"]:
                s.case("cross", f'co_cross("{spec}", "{mc}", "{how}")')
    for spec in ["hhhh", "kkkk", "hkhk"]:
        for mode in ["rev", "late"]:
            s.case("cross", f'co_cross("{spec}", "o", "move", "{mode}")')
    s.case("crossref", 'co_crossref()')
    for before, after in [("om", "om"), ("m", "o"), ("", "mo")]:
        s.case("big", f'co_big("{before}", "{after}")')
    for how in ["stepx", "move", "cross"]:
        s.case("px", f'co_px("{how}")')
    s.case("turfchange", "co_turfchange()")
