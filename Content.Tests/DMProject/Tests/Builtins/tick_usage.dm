// world.tick_usage counts from the start of the tick, in percent of a tick
// (The test server keeps its tick rate, so a change of world.fps is not tested here.)

/proc/busy_until(percent)
	var/n = 0
	while(world.tick_usage < percent)
		n++
	return n

/proc/RunTest()
	var/a = world.tick_usage
	ASSERT(a >= 0)
	busy_until(a + 20)
	var/b = world.tick_usage
	ASSERT(b >= a + 20)
	ASSERT(world.tick_usage >= b)
	// Percent of a 1/fps tick: 12 * fps percent more is 120 ms, so timeofday moves on
	var/t0 = world.timeofday
	busy_until(b + 120 * world.fps / 10)
	ASSERT(world.timeofday - t0 >= 1 || world.timeofday < t0)
