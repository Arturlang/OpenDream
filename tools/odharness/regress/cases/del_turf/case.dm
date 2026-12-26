// del() replaces a turf with a new world.turf, and moves the turfs of an area to world.area
#define L(N, V) regress_log(N, V)
/world
	turf = /turf/base
	area = /area/outside
var/datum/glob
var/quiet = 1
var/n = 0
var/turfdel = 1
/world/Error(exception/e)
	L("error", "runtime")
/turf/base
	icon_state = "b"
	New(l)
		if(!quiet)
			L("  new", "base arg [isnull(l) ? "null" : l:type]")
		if(glob)
			L("  new", "[type] args [args.len] loc [loc?.type] con [contents.len] v [vars["v"]]")
		..()
	Del()
		if(glob)
			L("  del", "base")
		..()
	Entered(A)
		L("  entered", "[type]")
	Exited(A)
		L("  exited", "[type]")
	var/v
/turf/t
	var/v = 5
	var/datum/held
	New()
		L("  new", "[type]")
	Del()
		L("  del", "t con [contents.len] loc [loc.type] v [v]")
		if(turfdel)
			..()
			L("  after", "[isnull(src)]")
	Entered(A)
		L("  entered", "[type]")
	Exited(A)
		L("  exited", "[type]")
	proc/go()
		. = 3
		del(src)
		L("go", "after")
	proc/go2()
		var/turf/T = src
		del(T)
		L("go2", "after [isnull(src)] [src?.type]")
		return 4
	proc/nap()
		sleep(1)
		L("nap", "after [isnull(src)] [src?.type]")
/turf/plain
	var/v = 6
/turf/other
	New()
		L("  new", "other [type]")
/datum/h
	Del()
		L("  del", "h")
		..()
/area/outside
	Entered(A)
		L("  entered", "[type]")
	Exited(A)
		L("  exited", "[type]")
/area/k
	var/v = 5
	New()
		..()
	Del()
		L("  del", "area con [contents.len]")
		..()
		L("  after", "[isnull(src)]")
	Entered(A)
		L("  entered", "[type]")
	Exited(A)
		L("  exited", "[type]")
	proc/go()
		. = 3
		del(src)
		L("go", "after")
/area/stay
	Del()
		L("  del", "stay")
/obj/o
	Del()
		L("  del", "o")
		..()
	Move()
		L("  move", "o")
		return ..()
/obj/vis
/proc/st(turf/T)
	if(isnull(T)) return "null"
	return "[T.type] [T.x],[T.y] con [T.contents.len] ov [T.overlays.len] un [T.underlays.len] vis [T.vis_contents.len] loc [T.loc?.type] name [T.name] tag [T.tag] dir [T.dir] is [T.icon_state] lum [T.luminosity] dens [T.density] op [T.opacity] col [T.color] px [T.pixel_x] lay [T.layer] desc [T.desc] tr [T.transform ? "[T.transform]" : "null"] verbs [T.verbs.len] mo [T.maptext]"
/proc/lst(list/A)
	var/r = ""
	for(var/x in A)
		if(isnull(x)) r += "null,"
		else
			var/datum/D = x
			r += "[D.type],"
	return "[A.len]: [r]"
/proc/setup(T)
	var/turf/A = locate(5,5,1)
	return new T(A)
/proc/look_run()
	glob = new /datum/h
	L("start", st(locate(5,5,1)))
	for(var/ty in list(/turf/t, /turf/plain, /turf/base))
		L("==", "[ty]")
		var/turf/A = setup(ty)
		A.name = "nm"
		A.tag = "tt"
		A.dir = 4
		A.icon_state = "zz"
		A.luminosity = 2
		A.density = 1
		A.opacity = 1
		A.color = "#ff0000"
		A.pixel_x = 3
		A.layer = 3
		A.desc = "ds"
		A.maptext = "mm"
		A.transform = matrix(2, 0, 0, 0, 2, 0)
		A.overlays += "x"
		A.underlays += "y"
		var/obj/vis/V = new
		A.vis_contents += V
		A.verbs += /proc/pverb
		if(ty == /turf/t)
			A:held = new /datum/h
		A.vars["v"] = 9
		var/obj/o/O = new(A)
		var/obj/o/O2 = new(A)
		var/mob/M = new(A)
		var/list/R = list(A)
		var/list/K = list()
		K[A] = 1
		var/r = "\ref[A]"
		L("before", st(A))
		del(A)
		L("var", "[isnull(A)]")
		L("list", "[lst(R)] | [lst(K)]")
		L("ref same", "[r == "\ref[locate(5,5,1)]"] [R[1] == locate(5,5,1)] tag [isnull(locate("tt"))]")
		L("now", st(locate(5,5,1)))
		L("v", "[locate(5,5,1):vars["v"]]")
		L("O loc", "[isnull(O)] [O?.loc?.type] [M?.loc?.type] vislocs [V.vis_locs.len]")
		del(O)
		del(O2)
		del(M)
		del(V)
	L("==", "area base")
	var/area/k/AR = new
	AR.contents += locate(5,5,1)
	var/obj/o/Q = new(locate(5,5,1))
	setup(/turf/t)
	del(locate(5,5,1))
	L("call del", st(locate(5,5,1)))
	var/turf/Z = setup(/turf/t)
	var/list/ZL = list(Z)
	del(Z)
	L("in area", "[st(locate(5,5,1))] [lst(ZL)]")
	var/list/AL = list(AR)
	del(AR)
	AL = null
	L("area del", "[isnull(AR)]")
	L("turf", st(locate(5,5,1)))
	L("obj", "[isnull(Q)] [Q?.loc?.type]")
	AR = new
	AR.contents += locate(5,5,1)
	AR.contents += locate(6,5,1)
	L("area go", "[AR.go()]")
	L("turfs", "[st(locate(5,5,1))]")
	L("turfs", "[st(locate(6,5,1))]")
	var/area/stay/SA = new
	SA.contents += locate(7,7,1)
	AL = list(SA)
	del(SA)
	L("stay area", "[lst(AL)] [st(locate(7,7,1))]")
	turfdel = 0
	var/turf/B = setup(/turf/t)
	var/list/BL = list(B)
	del(B)
	L("stay turf", "[isnull(B)] [lst(BL)] [st(locate(5,5,1))]")
	turfdel = 1
	B = locate(5,5,1)
/proc/pverb()
	set hidden = 1

/turf/tt
	New(l)
		if(!quiet)
			L("  new", "t arg [isnull(l) ? "null" : l:type] args [args.len]")
	proc/go()
		. = 3
		del(src)
		L("go", "after")
	proc/go2()
		var/turf/T = src
		del(T)
		L("go2", "after [isnull(src)] [src?.type] [isnull(T)]")
		return 4
	proc/nap()
		sleep(1)
		L("nap", "after [isnull(src)] [src?.type]")
	proc/sp()
		spawn(1)
			L("sp", "after [isnull(src)] [src?.type]")
/turf/slow
	Del()
		L("  del", "slow")
		sleep(1)
		L("  del", "slow later [type]")
		..()
		L("  del", "slow after [type]")
/turf/crash
	Del()
		L("  del", "crash")
		var/datum/N
		N.tag = "x"
/turf/direct
	Del()
		L("  del", "direct")
		..()
		L("  del", "direct after [type]")
/turf/repl
	Del()
		L("  del", "repl")
		if(n++ < 1)
			new /turf/t(src)
		L("  del", "repl after [type]")
/turf/again
	Del()
		L("  del", "again")
		if(n++ < 1)
			del(src)
		L("  del", "again after [type]")
/turf/again2
	Del()
		L("  del", "again2")
		if(n++ < 1)
			var/turf/T = src
			del(T)
		L("  del", "again2 after [type]")
/turf/again/base
	Del()
		L("  del", "wrong")
/area/kk
/area/slow
	Del()
		L("  del", "slow area")
		sleep(1)
		..()
/area/direct
	Del()
		L("  del", "direct area")
		..()
/proc/dsc(datum/D)
	if(isnull(D)) return "null"
	return "[D.type]"
/proc/mkturf(T)
	quiet = 1
	. = new T(locate(5,5,1))
	quiet = 0
/proc/regress_run()
	look_run()
	glob = null
	var/turf/B
	B = mkturf(/turf/tt)
	L("go", "[B:go()]")
	B = mkturf(/turf/tt)
	L("go2", "[B:go2()]")
	B = mkturf(/turf/tt)
	spawn()
		B:nap()
	sleep(0)
	del(B)
	sleep(2)
	B = mkturf(/turf/tt)
	B:sp()
	del(B)
	sleep(2)
	B = mkturf(/turf/tt)
	spawn()
		B:nap()
	sleep(0)
	new /turf/base(B)
	sleep(2)
	for(var/T in list(/turf/slow, /turf/crash, /turf/direct, /turf/repl, /turf/again2, /turf/again))
		n = 0
		L("==", "[T]")
		B = mkturf(T)
		var/list/R = list(B)
		del(B)
		L("turf", "[isnull(B)] [dsc(R[1])]")
		sleep(2)
		L("later", "[dsc(R[1])]")
	L("==", "direct call")
	B = mkturf(/turf/direct)
	L("ret", "[B.Del()]")
	L("turf", "[dsc(B)]")
	B = mkturf(/turf/tt)
	L("ret", "[B.Del()]")
	L("turf", "[dsc(B)]")
	L("==", "areas")
	for(var/T in list(/area/kk, /area/slow, /area/direct))
		var/area/A = new T
		A.contents += locate(6,6,1)
		var/area/A2 = A
		del(A)
		L("area", "[dsc(A)] [T == /area/slow ? dsc(A2) : ""]")
		L("loc", "[dsc(get_step(locate(6,6,1),0).loc)]")
		sleep(2)
		L("loc later", "[dsc(get_step(locate(6,6,1),0).loc)]")
	var/area/direct/A3 = new
	A3.contents += locate(6,6,1)
	A3.Del()
	L("loc", "[dsc(get_step(locate(6,6,1),0).loc)]")
