// BYOND 516: a background loop lets waiting procs run only after it has run for a while (about 50 ms),
// not at every loop end.
/var/bg_slice_iter = 0
/var/bg_slice_first = 0

/proc/bg_slice_side()
	bg_slice_first = bg_slice_iter

/proc/bg_slice_loop()
	set background = 1
	var/t0 = world.timeofday
	while(!bg_slice_first && world.timeofday - t0 < 3)
		bg_slice_iter++

/proc/RunTest()
	spawn(0)
		bg_slice_side()
	bg_slice_loop()
	ASSERT(bg_slice_first > 100)
