// T72 (TGMC Royal Bulwark): generator("square", 0, 112, LINEAR_RAND). Numbers are the size on each axis.
// OD took them as vectors of 0: every point was 0,0.
/proc/RunTest()
	var/generator/gen = generator("square", 0, 112, LINEAR_RAND)
	var/far = 0
	var/right = 0
	for(var/i in 1 to 200)
		var/vector/v = gen.Rand()
		var/edge = max(abs(v.x), abs(v.y))
		ASSERT(edge <= 112.01)
		far = max(far, edge)
		if(v.x > 0)
			right++
	ASSERT(far > 50)
	// Even both ways: LINEAR_RAND on each axis put all points at the top right
	ASSERT(right > 40 && right < 160)
