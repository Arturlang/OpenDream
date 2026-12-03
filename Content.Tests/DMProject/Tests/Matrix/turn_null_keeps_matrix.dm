// Turn() with no number returns the matrix as it is, and the matrix stays usable.
// OD returned it without a reference, so it was deleted (TGMC hitscan_projectile_effect: Turn(null), then Scale).
/proc/RunTest()
	var/matrix/M = matrix()
	M.Turn(null)
	M.Scale(1, 2)
	ASSERT(M.e == 2)
	var/obj/O = new
	var/matrix/T = O.transform
	T.Turn(null)
	T.Scale(1, 3)
	ASSERT(T.e == 3)
