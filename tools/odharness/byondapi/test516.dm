// The BYOND 516.1674 Byondapi functions through testlib (run.py puts BT_LIB, the library's path, in front).
// The same results on BYOND 516 (32-bit testlib) and on OpenDream.

/datum/bt
/datum/bt/child

/datum/bt_twice/proc/twice(x)
	return x * 2

/proc/bt_gtwice(x)
	return x * 2

var/global/bt_gnum = 5
var/global/list/bt_glist = list("a")
var/global/datum/bt/bt_gdatum

// OpenDream takes no arglist() in call_ext()
/proc/bt(name, a1, a2, a3, a4, a5)
	switch(length(args))
		if(1)
			return call_ext(BT_LIB, "byond:[name]")()
		if(2)
			return call_ext(BT_LIB, "byond:[name]")(a1)
		if(3)
			return call_ext(BT_LIB, "byond:[name]")(a1, a2)
		if(5)
			return call_ext(BT_LIB, "byond:[name]")(a1, a2, a3, a4)
		if(6)
			return call_ext(BT_LIB, "byond:[name]")(a1, a2, a3, a4, a5)

/proc/RunTest()
	// The world value a library makes itself (World, 0): tg's navmap reads world.maxx/maxy/maxz so
	ASSERT(bt("t_worldmaxx") == world.maxx)

	// ByondValue_Equiv: a ~= b
	ASSERT(bt("t_equiv", list(1, 2), list(1, 2)) == 1)
	ASSERT(bt("t_equiv", list(1, 2), list(2, 1)) == 0)
	ASSERT(bt("t_equiv", "a", "a") == 1)
	ASSERT(bt("t_equiv", 1, 2) == 0)

	// ByondValue_IsType: istype(v, text2path(t))
	var/datum/bt/child/C = new
	ASSERT(bt("t_istype", C, "/datum/bt") == 1)
	ASSERT(bt("t_istype", C, "/datum/bt/child") == 1)
	ASSERT(bt("t_istype", C, "/obj") == 0)
	ASSERT(bt("t_istype", C, "/no/such/type") == 0)
	ASSERT(bt("t_istype", 5, "/datum") == 0)

	// Byond_CreateListLen: new /list(n)
	var/list/L3 = bt("t_listlen", 3)
	ASSERT(islist(L3) && length(L3) == 3 && isnull(L3[1]) && isnull(L3[3]))
	L3[2] = "kept"
	ASSERT(L3[2] == "kept")

	// Byond_CreateDimensionalList: new /list(2, 3)
	var/list/D = bt("t_dimlist", 2, 3)
	ASSERT(islist(D) && length(D) == 2)
	var/list/D1 = D[1]
	var/list/D2 = D[2]
	ASSERT(islist(D1) && islist(D2) && length(D1) == 3 && length(D2) == 3 && D1 != D2)

	// Byond_ListRemove: items as items (a list too), count of removed
	var/list/sub = list(9)
	var/list/R = list(1, 2, 3, 2, C, sub, 9)
	ASSERT(bt("t_listremove", R, 2, C, sub, 7) == 3)
	ASSERT(length(R) == 4 && R[1] == 1 && R[2] == 2 && R[3] == 3 && R[4] == 9)
	ASSERT(bt("t_listremove", R) == 0)

	// Byond_Return with no waiting proc: false
	var/ret = bt("t_return")
	ASSERT(copytext(ret, 1, 3) == "0|")

	// Byond_SetLastError / Byond_LastError(buf, buflen)
	var/le = bt("t_lasterror", "hello")
	world.log << "lasterror: [le]"
	ASSERT(le == "1:6:hello|0:6:hel|1:1:")

	// NSV-4: global vars through the global value (World, 1), as byondapi-rs (auxmos) and meowtonin read them
	ASSERT(bt("t_globalread", "bt_gnum") == 5)
	ASSERT(bt("t_globalread", "bt_glist") == bt_glist)
	ASSERT(copytext(bt("t_globalread", "bt_no_such_global"), 1, 7) == "ERR:1:")
	// each read gives the object back with a ref of its own: reads must not use up the global's
	bt_gdatum = new /datum/bt
	for(var/i in 1 to 5)
		ASSERT(bt("t_globalread", "bt_gdatum") == bt_gdatum)
	bt_gdatum.tag = "bt_still_here"
	ASSERT(bt("t_globalwrite", "bt_gnum", 7) == 1)
	ASSERT(bt_gnum == 7)

	// NSV-4: Byond_CallProcByStrId on built-in procs (byondapi-rs push_list is list.Add); DM procs as before
	var/list/LA = list(1)
	ASSERT(isnull(bt("t_call", LA, "Add", 2)))
	ASSERT(length(LA) == 2 && LA[2] == 2)
	ASSERT(bt("t_call", LA, "Find", 2) == 2)
	ASSERT(bt("t_call", new /datum/bt_twice, "twice", 4) == 8)
	ASSERT(bt("t_callglobal", "bt_gtwice", 5) == 10)
	// a built-in global proc by name: null, no error (BYOND 516)
	ASSERT(isnull(bt("t_callglobal", "max", 5)))

	// NSV-4: Byond_LocateIn (auxmos katmos: locate(turf) in a list). OD threw NotImplementedException through
	// the library's frames and the server hung.
	var/datum/bt/child/C2 = new
	var/list/LL = list(1, C2, "x")
	ASSERT(bt("t_locatein", C2, LL) == C2)
	// an object stands for its type on BYOND 516: C is not in LL, C2 of its type is
	ASSERT(bt("t_locatein", C, LL) == C2)
	ASSERT(isnull(bt("t_locatein", new /datum/bt_twice, LL)))
	ASSERT(bt("t_locatein", 1, LL) == 1)
	ASSERT(isnull(bt("t_locate", C)))
	ASSERT(bt("t_locatein", /datum/bt, LL) == C2)
	ASSERT(isnull(bt("t_locatein", /obj, LL)))
	ASSERT(bt("t_locatein", ref(C2), LL) == C2)
	ASSERT(bt("t_locate", ref(C2)) == C2)
	C2.tag = "bt_tagged"
	ASSERT(bt("t_locate", "bt_tagged") == C2)
	ASSERT(bt("t_locate", /turf) == locate(/turf))

	// The objects the library saw are still there
	ASSERT(!isnull(C) && istype(C, /datum/bt/child))
	ASSERT(length(sub) == 1)
