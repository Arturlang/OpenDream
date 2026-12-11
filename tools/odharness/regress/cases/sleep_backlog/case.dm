// space2003 (SS13 of 2003): sleep(-1) and `set background = 1` yielded at every call / loop end on OD.
// BYOND 516 goes on at once and lets the procs that wait run only after about 50 ms of running
// (the same at any fps). Neither ends the tick: procs of later ticks wait while work of this tick remains.

/world
	loop_checks = 0

var/list/order = list()
var/side_runs = 0
var/side_first = 0
var/iter = 0
var/stop_side = 0
var/ticker_runs = 0

/proc/add(t)
	order += t

/proc/side()
	while(!stop_side)
		side_runs++
		if(!side_first)
			side_first = iter
		sleep(0)

/proc/ticker()
	while(!stop_side)
		ticker_runs++
		sleep(1)

/proc/bg_loop()
	set background = 1
	var/t0 = world.timeofday
	while(world.timeofday - t0 < 10)
		iter++

/proc/neg_loop()
	var/t0 = world.timeofday
	while(world.timeofday - t0 < 10)
		iter++
		sleep(-1)

/proc/bucket(n)
	if(n == 0)
		return "none"
	if(n <= 60)
		return "few"
	return "many"

/proc/run_loop(name)
	side_runs = 0
	side_first = 0
	ticker_runs = 0
	iter = 0
	stop_side = 0
	spawn(0) side()
	spawn(0) ticker()
	var/t0 = world.time
	call(text2path("/proc/[name]"))()
	regress_log("[name] side runs in 1 s", bucket(side_runs))
	regress_log("[name] first side run after 100+ iterations", side_first > 100)
	regress_log("[name] ticks passed", (world.time - t0) / world.tick_lag)
	regress_log("[name] next-tick sleeper runs", ticker_runs)
	stop_side = 1
	sleep(2)

/proc/regress_run()
	add("main start")
	spawn(0)
		add("s0 a")
	spawn(0)
		add("s0 b")
		sleep(-1)
		add("s0 b after sleep(-1)")
	spawn(0)
		add("s0 c")
		sleep(0)
		add("s0 c after sleep(0)")
	spawn(-1)
		add("s-1 d")
	add("main before sleep(-1)")
	sleep(-1)
	add("main after sleep(-1)")
	sleep(0)
	add("main after sleep(0)")
	spawn(0)
		add("s0 e")
	sleep(-1)
	add("main after 2nd sleep(-1)")
	sleep(1)
	for(var/i in 1 to order.len)
		regress_log("order [i]", order[i])
	run_loop("bg_loop")
	run_loop("neg_loop")
