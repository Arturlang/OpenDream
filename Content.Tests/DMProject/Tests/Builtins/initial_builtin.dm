// initial() of some built-in vars. Values from BYOND 516.1686.
/obj/ib_scaled
	transform = matrix(2, 0, 0, 0, 2, 0)

/proc/RunTest()
	var/obj/O = new
	var/list/V = initial(O.vars)
	ASSERT(islist(V))
	ASSERT(length(V) == length(O.vars))
	var/matrix/M = initial(O.transform)
	ASSERT(istype(M, /matrix))
	ASSERT(M.a == 1 && M.b == 0 && M.c == 0 && M.d == 0 && M.e == 1 && M.f == 0)
	var/image/I = new
	ASSERT(initial(I.dir) == SOUTH)
	ASSERT(initial(I.invisibility) == 0)
	ASSERT(initial(I.x) == 0)
	ASSERT(I.x == 0)
	var/datum/D = new
	ASSERT(islist(initial(D.vars)))
