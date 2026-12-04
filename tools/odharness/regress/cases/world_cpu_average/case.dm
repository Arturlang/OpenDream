// world.cpu is the mean tick usage of the last 16 ticks (BYOND 516, recorded). OD gave the last tick only:
// after the 2.5 s tick of TGMC's marine spawn it read 5000, and TGMC's stoplag() (DELTA_CALC uses world.cpu)
// then slept 50 times longer. Values are put in bands: the idle part of a tick changes from run to run.

/world
	fps = 20
	loop_checks = 0

/proc/cpu_busy(pct)
	var/end = world.tick_usage + pct
	while(world.tick_usage < end)
		pass()

/proc/pass()

/proc/cpu_band(c)
	if(c < 10)
		return "idle"
	if(c < 80)
		return "low"
	if(c < 140)
		return "100ish"
	return "high"

/proc/regress_run()
	sleep(10)
	// One tick of 1600%: 1600 / 16 = 100 for the next 16 ticks
	sleep(1)
	cpu_busy(1600)
	var/list/bands = list()
	var/peak = 0
	var/n100 = 0
	for(var/i in 1 to 24)
		sleep(world.tick_lag)
		var/b = cpu_band(world.cpu)
		bands += b
		if(b == "100ish")
			n100++
		peak = max(peak, world.cpu)
	regress_log("after_1600_peak", cpu_band(peak))
	regress_log("after_1600_ticks_near_100", n100 >= 14 && n100 <= 17 ? "14-17" : "[n100]")
	regress_log("after_1600_first", bands[1])
	regress_log("after_1600_last", bands[24])

	// 30% in each tick: the mean grows to 30 in 16 ticks and stays there
	var/list/steady = list()
	for(var/i in 1 to 24)
		cpu_busy(30)
		sleep(world.tick_lag)
		steady += world.cpu
	regress_log("steady_30_tick2", steady[2] < 15 ? "under 15" : "15 or more")
	regress_log("steady_30_tick24", steady[24] >= 25 && steady[24] < 45 ? "25-45" : "[round(steady[24])]")
