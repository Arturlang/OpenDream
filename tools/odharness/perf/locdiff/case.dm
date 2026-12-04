// Guard for engine-side movement work (perf). Many seeded loc changes: to turfs on two z-levels, to null, into
// containers and nested containers, Move(), step(), x set, delete while inside, a mob put on a turf and taken
// off in the same proc. Crossed()/Entered() overrides move things too. After each step it logs loc and x/y/z of
// each atom, the contents of each container and turf in order, and some locate()/range()/view() answers.

/world
	maxz = 2

var/seed = 4242
var/list/all = list()
var/made = 0
var/moves_in_hooks = 0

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

/obj/churn
	var/trap = FALSE

/obj/churn/Crossed(atom/movable/O)
	regress_log("hook", "[name] crossed by [O.name]")
	if (trap && (++moves_in_hooks % 3) == 0 && !is_inside(src, O))
		O.loc = locate(1, 1, 1)
	..()

/obj/churn/Uncrossed(atom/movable/O)
	regress_log("hook", "[name] uncrossed by [O.name]")
	..()

/obj/churn/Entered(atom/movable/O, atom/old)
	regress_log("hook", "[name] entered by [O.name] from [locname(old)]")
	..()

/obj/churn/Exited(atom/movable/O, atom/newloc)
	regress_log("hook", "[name] exited by [O.name] to [locname(newloc)]")
	..()

/mob/churnmob
	density = 1

/turf/Entered(atom/movable/O, atom/old)
	if (O.name == "m1" && x == 5 && y == 5)
		regress_log("hook", "m1 on 5,5 from [locname(old)]")
		for (var/obj/churn/C in src)
			if (C != O)
				C.loc = null
				break
	..()

/proc/make(i)
	made++
	var/atom/movable/A
	switch (i % 4)
		if (0)
			A = new /mob/churnmob(locate(rnd(10), rnd(10), rnd(2)))
			A.name = "m[made]"
		if (1)
			var/obj/churn/C = new(locate(rnd(10), rnd(10), rnd(2)))
			C.trap = TRUE
			C.density = 1
			A = C
			A.name = "t[made]"
		else
			A = new /obj/churn(null)
			A.name = "o[made]"
	return A

/proc/dump(step)
	for (var/atom/movable/A in all)
		regress_log("s[step]", "[A.name] [locname(A.loc)] [A.x],[A.y],[A.z] c=[names(A.contents)]")
	for (var/z in 1 to 2)
		for (var/y in 1 to 10)
			for (var/x in 1 to 10)
				var/turf/T = locate(x, y, z)
				if (length(T.contents))
					regress_log("s[step]", "[locname(T)] c=[names(T.contents)]")
	var/atom/movable/P = all[1 + (step % length(all))]
	if (isturf(P.loc))
		regress_log("s[step]", "q [P.name] locate=[locname(locate(P.x, P.y, P.z))] range1=[names(range(1, P))] view2=[names(view(2, P))] orange2=[names(orange(2, P.loc))] here=[locname(locate(/obj/churn) in P.loc)]")

/proc/regress_run()
	for (var/i in 1 to 10)
		all += make(i)
	for (var/step in 1 to 400)
		var/index = rnd(length(all))
		var/atom/movable/A = all[index]
		var/op = rnd(9)
		var/turf/T = locate(rnd(10), rnd(10), rnd(2))
		var/atom/movable/B = all[rnd(length(all))]
		switch (op)
			if (1)
				A.loc = T
				regress_log("op[step]", "[A.name] loc turf [locname(T)]")
			if (2)
				A.loc = null
				regress_log("op[step]", "[A.name] loc null")
			if (3)
				if (B != A && !is_inside(B, A))
					A.loc = B
					regress_log("op[step]", "[A.name] loc into [B.name]")
			if (4)
				var/turf/near = isturf(A.loc) ? get_step(A.loc, pick_dir()) : T
				var/r = A.Move(near)
				regress_log("op[step]", "[A.name] Move [locname(near)] = [r]")
			if (5)
				var/d = pick_dir()
				var/r = step(A, d)
				regress_log("op[step]", "[A.name] step [d] = [r]")
			if (6)
				if (isturf(A.loc))
					A.x = rnd(10)
					regress_log("op[step]", "[A.name] x set")
			if (7)
				regress_log("op[step]", "[A.name] del")
				all[index] = make(index)
				del(A)
			if (8)
				// oranges_ear: on a turf for one question, then off
				var/atom/old = A.loc
				A.loc = T
				regress_log("op[step]", "[A.name] ear [locname(T)] hearers=[names(hearers(2, T))]")
				A.loc = old
			if (9)
				A.loc = locate(5, 5, 1)
				regress_log("op[step]", "[A.name] to 5,5")
		// Atoms deleted by a container's deletion are gone from all
		for (var/i in 1 to length(all))
			if (isnull(all[i]))
				all[i] = make(i)
		dump(step)

/proc/pick_dir()
	var/list/dirs = list(NORTH, SOUTH, EAST, WEST, NORTHEAST, NORTHWEST, SOUTHEAST, SOUTHWEST)
	return dirs[rnd(8)]
