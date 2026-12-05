// An image's loc holds one ref to its loc. TGMC's shuttle docker moves 63 images over the ground each step:
// OD took a ref from the old loc on each move and never gave one to the new loc.
/proc/RunTest()
	world.maxx = 2
	world.maxy = 1
	world.maxz = 1

	var/turf/A = locate(1, 1, 1)
	var/turf/B = locate(2, 1, 1)
	var/a0 = refcount(A)
	var/b0 = refcount(B)

	var/image/I = image(null, A, "red")
	ASSERT(refcount(A) == a0 + 1)
	I.loc = B
	ASSERT(refcount(A) == a0)
	ASSERT(refcount(B) == b0 + 1)
	for(var/i in 1 to 10)
		I.loc = A
		I.loc = B
	ASSERT(refcount(A) == a0)
	ASSERT(refcount(B) == b0 + 1)
	I.loc = null
	ASSERT(refcount(B) == b0)

	var/list/L = list()
	for(var/i in 1 to 5)
		L += image(null, A, "blue")
	ASSERT(refcount(A) == a0 + 5)
	L = null
	ASSERT(refcount(A) == a0)
