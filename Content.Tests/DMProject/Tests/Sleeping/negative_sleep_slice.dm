// BYOND 516: sleep(-1) in a busy loop does not let the procs that wait in this tick run, however long it runs
// (only outside events count as a backlog). Kept under 2**20 iterations: there loop_checks makes it background.
/var/neg_slice_iter = 0
/var/neg_slice_side = 0

/proc/neg_slice_side()
	neg_slice_side = 1

/proc/RunTest()
	spawn(0)
		neg_slice_side()
	var/t0 = world.timeofday
	while(world.timeofday - t0 < 2 && neg_slice_iter < 200000)
		neg_slice_iter++
		sleep(-1)
	ASSERT(neg_slice_side == 0)
	sleep(0)
	ASSERT(neg_slice_side == 1)
