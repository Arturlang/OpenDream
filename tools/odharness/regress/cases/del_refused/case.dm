// An object survives if its Del() doesn't call the parent, but del() still clears the var
#define L(N, V) regress_log(N, V)
var/mode = 0
var/datum/glob
var/calls = 0
var/n = 0
var/datum/other
/world/Error(exception/e)
	L("error", "runtime")
/datum/k
	var/v = 5
	var/list/li
	var/datum/k/other
	Del()
		calls++
		L("  del", "[type] mode [mode] v [v]")
		switch(mode)
			if(1)
				..()
			if(6)
				glob = src
			if(7)
				glob = src
				..()
			if(8)
				glob = src
				sleep(1)
				L("  slept", "[isnull(src)]")
				..()
			if(9)
				sleep(1)
				L("  slept", "[isnull(src)]")
			if(10)
				sleep(1)
				L("  slept", "[isnull(src)]")
				..()
			if(11)
				glob = new /datum/k
/proc/mk()
	var/datum/k/D = new
	D.v = rand(1,1)
/proc/mko()
	new /obj/k
/obj/k
	var/v = 5
	Del()
		calls++
		L("  del", "obj mode [mode]")
		if(mode == 1)
			..()
		if(mode == 6)
			glob = src
/datum/counted
	var/n = 0
	Del()
		n++
		L("  del", "counted [n]")
/proc/mkc()
	var/datum/counted/C = new
	C.li2 = list(C)
/datum/counted/var/list/li2
/proc/gc(m)
	mode = m
	glob = null
	L("== gc", "[m]")
	mk()
	L("after mk", "[isnull(glob)]")
	sleep(3)
	L("later", "[isnull(glob)]")
	if(glob)
		glob = null
		L("dropped", "again")
		sleep(3)
	mode = 1
/proc/getk()
	return glob
/datum/holder
	var/datum/k/h
	var/n = 0
	proc/idx()
		n++
		return 1
	proc/getsrc()
		return h
/datum/again
	Del()
		L("  del", "again")
		del(src)
		L("  againafter", "[isnull(src)]")
/datum/again2
	Del()
		var/datum/again2/A = src
		L("  del", "again2")
		del(A)
		L("  again2after", "[isnull(src)] [isnull(A)]")
/datum/againsleep
	Del()
		L("  del", "againsleep")
		var/datum/A = src
		sleep(1)
		if(mode == 0)
			mode = 1
			del(A)
			L("  againsleepafter", "[isnull(src)] [isnull(A)]")
/proc/killer(datum/D)
	del(D)
	L("killer", "after [isnull(D)]")
	return 3
/datum/stack
	proc/go()
		var/r = killer(src)
		L("stack go", "after [isnull(src)] [r]")
		return 4
	proc/outer()
		var/r = go()
		L("stack outer", "after [isnull(src)] [r]")
		return 5
	proc/self()
		del(src)
		L("stack self", "after")
		return 6
	proc/outer2()
		var/r = self()
		L("stack outer2", "after [isnull(src)] [r]")
		return 7
	proc/viavar()
		var/datum/D = src
		del(D)
		L("viavar", "after [isnull(src)]")
		return 8
	proc/dot()
		. = 9
		del(src)
	proc/nap()
		sleep(1)
		L("nap", "after [isnull(src)]")
	proc/napnosrc()
		src = null
		sleep(1)
		L("napnosrc", "after [isnull(src)]")
	proc/sp()
		spawn(1)
			L("sp", "after [isnull(src)]")
	proc/srcnull()
		src = null
		L("srcnull", "goes on")
/datum/stay
	Del()
		L("  del", "stay")
	proc/viavar()
		var/datum/D = src
		del(D)
		L("stay viavar", "after [isnull(src)] [isnull(D)]")
		return 8
	proc/self()
		. = 4
		del(src)
		L("stay self", "after")
/datum/argdel
	Del()
		L("  del", "argdel [args.len]")
		..()
/datum/retdel
	Del()
		. = ..()
		L("  retdel", "after")
/datum/child
	Del()
		L("  del", "child1")
		..()
		L("  del", "child1 after")
/datum/child/two
	Del()
		L("  del", "child2")
		..()
		L("  del", "child2 after")
/datum/callglob
	Del()
		L("  del", "callglob")
		helper()
		L("  del", "callglob after")
	proc/helper()
		L("  del", "helper")
/datum/tryit
	Del()
		try
			..()
		catch
			L("  tryit", "catch")
		L("  tryit", "after")

/datum/orderk
	Del()
		L("  del", "orderk glob [isnull(glob)] src [isnull(src)]")
/datum/guard
	var/n = 0
	Del()
		if(n++)
			L("  del", "guard nested")
			return ..()
		L("  del", "guard")
		del(src)
		L("  guard", "after")
/datum/guardb
	var/n = 0
	Del()
		if(n++)
			L("  del", "guardb nested")
			..()
			return
		L("  del", "guardb")
		killer(src)
		L("  guardb", "after [isnull(src)]")
/datum/survivor
	var/n = 0
	Del()
		n++
		L("  del", "survivor [n]")
		if(mode == 6)
			glob = src
/proc/mks()
	new /datum/survivor
/proc/dropref()
	var/datum/survivor/S = new
	var/r = "\ref[S]"
	return r
/proc/procs_run()
	glob = new /datum/orderk
	del(glob)
	mode = 0
	// survives an explicit del, then loses its last ref
	glob = new /datum/survivor
	var/datum/survivor/V = glob
	del(glob)
	del(V)
	L("survivor", "gone")
	// comes back from its last ref, then an explicit del, then its last ref again
	mode = 6
	mks()
	mode = 0
	L("back", "[isnull(glob)]")
	V = glob
	glob = null
	var/datum/survivor/V2 = V
	del(V)
	L("back del", "[isnull(V2)]")
	V2 = null
	L("back gone", "x")
	L("locate gone", "[isnull(locate(dropref()))]")
	for(var/t in list(/datum/guard, /datum/guardb))
		var/datum/D = new t
		var/list/R = list(D)
		del(D)
		L("[t]", "[isnull(R[1])]")
	// procs
	var/datum/stack/S = new
	L("killer", "[S.go()]")
	S = new
	L("outer", "[S.outer()]")
	S = new
	L("outer2", "[S.outer2()]")
	S = new
	L("viavar", "[S.viavar()]")
	S = new
	L("dot", "[S.dot()]")
	S = new
	spawn()
		S.nap()
	sleep(0)
	del(S)
	sleep(2)
	S = new
	spawn()
		S.napnosrc()
	sleep(0)
	del(S)
	sleep(2)
	S = new
	S.sp()
	del(S)
	sleep(2)
	S = new
	S.srcnull()
	var/datum/stay/Y = new
	L("stay", "[Y.viavar()]")
	L("stay", "[Y.self()] [isnull(Y)]")
	var/datum/argdel/AD = new
	del(AD)
	var/datum/retdel/RD = new
	del(RD)
	var/datum/child/two/C2 = new
	del(C2)
	var/datum/callglob/CG = new
	del(CG)
	var/datum/tryit/TI = new
	var/list/TL = list(TI)
	del(TI)
	L("tryit", "[isnull(TL[1])]")
	var/datum/child/two/C3 = new
	L("direct", "[C3.Del()]")
	L("direct", "[isnull(C3)]")
	var/datum/plain = new
	L("directplain", "[plain.Del()]")
	L("directplain", "[isnull(plain)]")
	var/list/LL = list(1)
	var/list/LK = LL
	try
		del(LL)
		L("list", "[isnull(LL)] [isnull(LK)]")
	catch(var/exception/e4)
		L("dellist", "[e4.name]")

/datum/redo
	var/tagged = 0
	Del()
		n++
		if(n > 4)
			L("  stop", "x")
			return
		L("  del", "redo [n]")
		if(mode == 1)
			other = src
		if(mode == 2)
			var/datum/A = src
			del(A)
			L("  after", "[isnull(src)]")
			return
		del(src)
/datum/slowk
	Del()
		n++
		L("  del", "slowk [n]")
		sleep(1)
		L("  slept", "[isnull(src)]")
/proc/one()
	var/datum/redo/A = new
	. = ref(A)
	del(A)
/proc/lose()
	var/datum/redo/A = new
	. = ref(A)
/proc/slowone()
	var/datum/slowk/A = new
	. = ref(A)
	del(A)
/proc/two()
	var/datum/redo/A = new
	var/datum/redo/B = A
	. = ref(A)
	del(A)
	L("two", "[isnull(B)]")
/proc/there(r)
	return isnull(locate(r)) ? "gone" : "there"
/proc/redo_run()
	for(mode in 0 to 2)
		L("==", "[mode]")
		n = 0
		L("one", there(one()))
		if(mode == 1)
			L("other", "[isnull(other)]")
			other = null
		n = 0
		L("gc", there(lose()))
		if(mode == 1)
			L("other", "[isnull(other)]")
			other = null
		n = 0
		L("two", there(two()))
		other = null
	n = 0
	var/r = slowone()
	L("slow", there(r))
	sleep(3)
	L("slow", there(r))

/proc/kinds_run()
	for(var/t in list(/datum, /obj, /mob, /area, /image, /mutable_appearance, /sound, /icon, /matrix, /exception))
		for(var/m in list("none", "parent", "sleep", "crash"))
			how = m
			var/path = text2path("[t]/kept")
			var/datum/D = t == /obj || t == /mob ? new path(locate(2, 2, 1)) : new path
			D.tag = "keep"
			var/list/R = list(D)
			del(D)
			var/turf/T = locate(2, 2, 1)
			L("[t] [m]", "[isnull(D)] [isnull(R[1])] [isnull(locate("keep"))] [T.contents.len]")
			sleep(2)
			L("[t] [m] later", "[isnull(R[1])]")
			how = "parent"
			D = R[1]
			R.Cut()
			del(D)

var/how
/proc/may_go()
	if(how == "sleep")
		sleep(1)
	if(how == "crash")
		var/datum/N
		N.tag = "x"
	return how != "none"
/datum/kept/Del()
	L("  del", "datum")
	if(may_go())
		..()
/obj/kept/Del()
	L("  del", "obj")
	if(may_go())
		..()
/mob/kept/Del()
	L("  del", "mob")
	if(may_go())
		..()
/area/kept/Del()
	L("  del", "area")
	if(may_go())
		..()
/image/kept/Del()
	L("  del", "image")
	if(may_go())
		..()
/mutable_appearance/kept/Del()
	L("  del", "mutable_appearance")
	if(may_go())
		..()
/sound/kept/Del()
	L("  del", "sound")
	if(may_go())
		..()
/icon/kept/Del()
	L("  del", "icon")
	if(may_go())
		..()
/matrix/kept/Del()
	L("  del", "matrix")
	if(may_go())
		..()
/exception/kept/Del()
	L("  del", "exception")
	if(may_go())
		..()

/obj/box/Del()
	L("  del", "box [contents.len]")
/obj/goes/Del()
	L("  del", "goes [contents.len]")
	..()
/proc/boxes_run()
	how = "none"
	var/obj/box/B = new(locate(2, 2, 1))
	var/list/R = list(B)
	var/obj/kept/K = new(B)
	del(B)
	B = R[1]
	L("box", "[isnull(B)] [length(B?.contents)] [isnull(K)]")
	var/obj/goes/G = new(locate(2, 2, 1))
	K = new(G)
	del(G)
	L("goes", "[isnull(K)] loc [isnull(K?.loc)]")

/proc/lists_run()
	var/obj/O = new
	O.overlays += "x"
	var/list/li = O.overlays
	for(var/x in list(li, O.contents, O.vars, "text", 5, /obj, file("x.txt"), O.appearance))
		try
			del(x)
			L("bad", "ok")
		catch(var/exception/e)
			L("bad", "[e.name]")
	L("overlays", "[O.overlays.len]")
	del(O.transform)
	L("transform", "[isnull(O.transform)]")

/proc/regress_run()
	kinds_run()
	procs_run()
	redo_run()
	boxes_run()
	lists_run()
