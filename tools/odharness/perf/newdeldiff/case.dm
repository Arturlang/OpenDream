// Guard for speed work on atom creation and deletion (perf). Many seeded creates and deletes: on turfs, in
// containers, nested, null loc, deleted in New() and Initialize(), deleted while a proc holds a reference,
// created in another atom's Del(). Hooks (New, Del, Entered, Exited, Crossed, Uncrossed) log in order. After each
// step it logs loc and contents in order of each live atom, turf contents, counts of each type in world, and
// what held references read after their atom is deleted.

/world
	maxz = 2

var/seed = 7171
var/list/all = list()
var/made = 0
var/list/held = list()

/proc/rnd(n)
	seed = (seed * 75 + 74) % 65537
	return (seed % n) + 1

/proc/locname(atom/A)
	if (isnull(A))
		return "null"
	if (isturf(A))
		return "T([A.x],[A.y],[A.z])"
	return A.name

/proc/names(list/L)
	var/list/out = list()
	for (var/atom/movable/M in L)
		out += M.name
	return jointext(out, ",")

/proc/is_inside(atom/B, atom/A)
	var/atom/at = B
	while (at)
		if (at == A)
			return TRUE
		at = at.loc
	return FALSE

/obj/nd
	var/mode = 0 // 1: del in New, 2: make a child in New, 3: make an atom in Del

/obj/nd/New(loc, m)
	mode = m
	made++
	name = "o[made]"
	regress_log("hook", "[name] New at [locname(loc)] mode [mode]")
	..()
	if (mode == 1)
		regress_log("hook", "[name] del in New")
		del(src)
		return
	if (mode == 2)
		var/obj/nd/C = new(src, 0)
		regress_log("hook", "[name] child [C.name] loc [locname(C.loc)]")

/obj/nd/Del()
	regress_log("hook", "[name] Del loc [locname(loc)] c=[names(contents)]")
	if (mode == 3)
		var/obj/nd/N = new(loc, 0)
		regress_log("hook", "[name] made [N.name] in Del at [locname(N.loc)]")
		all += N
	..()

/obj/nd/Entered(atom/movable/O, atom/old)
	regress_log("hook", "[name] entered by [O.name] from [locname(old)]")
	..()

/obj/nd/Exited(atom/movable/O, atom/newloc)
	regress_log("hook", "[name] exited by [O.name] to [locname(newloc)]")
	..()

/obj/nd/Crossed(atom/movable/O)
	regress_log("hook", "[name] crossed by [O.name]")
	..()

/obj/nd/Uncrossed(atom/movable/O)
	regress_log("hook", "[name] uncrossed by [O.name]")
	..()

/mob/ndmob
	var/kill_init = FALSE

/mob/ndmob/New(loc, k)
	made++
	name = "m[made]"
	kill_init = k
	regress_log("hook", "[name] New at [locname(loc)]")
	..()
	if (kill_init)
		regress_log("hook", "[name] del in New after parent")
		del(src)

/mob/ndmob/Del()
	regress_log("hook", "[name] Del loc [locname(loc)] c=[names(contents)]")
	..()

/mob/ndmob/Entered(atom/movable/O, atom/old)
	regress_log("hook", "[name] entered by [O.name] from [locname(old)]")
	..()

/mob/ndmob/Exited(atom/movable/O, atom/newloc)
	regress_log("hook", "[name] exited by [O.name] to [locname(newloc)]")
	..()

/turf/Entered(atom/movable/O, atom/old)
	if (x == 5 && y == 5)
		regress_log("hook", "T(5,5,[z]) entered by [O.name] from [locname(old)]")
	..()

/turf/Exited(atom/movable/O, atom/newloc)
	if (x == 5 && y == 5)
		regress_log("hook", "T(5,5,[z]) exited by [O.name] to [locname(newloc)]")
	..()

/proc/place()
	switch (rnd(4))
		if (1)
			return null
		if (2)
			var/atom/movable/B = all.len ? all[rnd(all.len)] : null
			if (B && !QDEL(B))
				return B
	if (rnd(3) == 1)
		return locate(5, 5, rnd(2))
	return locate(rnd(10), rnd(10), rnd(2))

/proc/QDEL(atom/A)
	return isnull(A) || isnull(A.loc) && !(A in all)

/proc/make()
	var/where = place()
	var/k = rnd(10)
	var/atom/movable/A
	if (k == 1)
		A = new /mob/ndmob(where, rnd(4) == 1)
	else if (k == 2)
		A = new /obj/nd(where, 1)
	else if (k == 3)
		A = new /obj/nd(where, 2)
	else if (k == 4)
		A = new /obj/nd(where, 3)
	else
		A = new /obj/nd(where, 0)
	regress_log("make", "[isnull(A) ? "null" : A.name] at [locname(isnull(A) ? null : A.loc)]")
	if (!isnull(A))
		all += A

/proc/dump(step)
	for (var/atom/movable/A in all)
		regress_log("s[step]", "[A.name] [locname(A.loc)] [A.x],[A.y],[A.z] c=[names(A.contents)]")
	for (var/z in 1 to 2)
		for (var/y in 1 to 10)
			for (var/x in 1 to 10)
				var/turf/T = locate(x, y, z)
				if (length(T.contents))
					regress_log("s[step]", "[locname(T)] c=[names(T.contents)]")
	var/objs = 0
	var/mobs = 0
	for (var/obj/nd/O in world)
		objs++
	for (var/mob/ndmob/M in world)
		mobs++
	var/list/live = list()
	for (var/atom/movable/H in held)
		live += H.name
	regress_log("s[step]", "world obj=[objs] mob=[mobs] held=[length(held)] live=[jointext(live, ",")] nulls=[held.Find(null) ? "y" : "n"]")

/proc/holder(atom/movable/A, step)
	var/atom/movable/R = A
	sleep(1)
	regress_log("hold", "s[step] ref after sleep [isnull(R) ? "null" : R.name] [isnull(R) ? "-" : locname(R.loc)]")

/proc/regress_run()
	for (var/i in 1 to 12)
		make()
	for (var/step in 1 to 300)
		// Atoms deleted elsewhere read as null in all
		while (all.Find(null))
			all -= null
		var/op = rnd(8)
		var/atom/movable/A = all.len ? all[rnd(all.len)] : null
		switch (op)
			if (1, 2)
				make()
			if (3)
				if (A)
					regress_log("op[step]", "del [A.name] at [locname(A.loc)] c=[names(A.contents)]")
					all -= A
					del(A)
			if (4)
				if (A)
					held += A
					regress_log("op[step]", "hold and del [A.name]")
					var/atom/movable/R = A
					all -= A
					del(A)
					regress_log("op[step]", "local ref [isnull(R) ? "null" : R.name] held=[length(held)]")
			if (5)
				if (A)
					spawn(0)
						holder(A, step)
					regress_log("op[step]", "spawned holder of [A.name]")
			if (6)
				if (A)
					var/dest = place()
					if (dest != A && !(dest && is_inside(dest, A)))
						A.loc = dest
						regress_log("op[step]", "[A.name] loc [locname(dest)]")
			if (7)
				// A nest made and deleted in one proc
				var/obj/nd/P = new(locate(rnd(10), rnd(10), 1), 0)
				var/obj/nd/Q = new(P, 2)
				regress_log("op[step]", "nest [P.name] [Q.name] c=[names(P.contents)] qc=[names(Q.contents)]")
				del(P)
				regress_log("op[step]", "nest after del P=[isnull(P) ? "null" : "live"] Q=[isnull(Q) ? "null" : "live"]")
			if (8)
				if (A)
					regress_log("op[step]", "del [A.name] in a spawn")
					all -= A
					spawn(0)
						del(A)
		dump(step)
	sleep(2)
	dump(301)
