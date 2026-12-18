// OD only: the VS Code debugger (DAP). driver.py starts the server with the debug adapter, sets breakpoints
// by the BP: marks below and drives this world with commands in cmd.txt. Lines with a mark must keep their
// code: the driver finds them by the mark, not by number.

// As /tg/ after init: with no player the game pauses, and a paused game must still serve the debugger
/world
	sleep_offline = 1

/datum/thing
	var/name = "thing"
	var/list/items = list(1, 2, "three")

var/global/logged_in = 0

/proc/dbg_inner(a)
	var/x = a * 2 // BP:inner_first
	return x + 1 // BP:inner_return

/proc/dbg_outer(n)
	var/datum/thing/t = new
	var/total = 0
	total += dbg_inner(n) // BP:outer_call
	total += 100 // BP:outer_after
	return total + (t ? 0 : 1) // BP:outer_return

/proc/dbg_runtime()
	var/list/L = null
	L.Add(1) // BP:runtime_line
	regress_log("not reached", 1)

/proc/dbg_busy()
	regress_log("busy", "start")
	var/end = world.timeofday + 40
	var/i = 0
	while(world.timeofday < end)
		i++ // BP:busy_loop
	regress_log("busy", "end")

/proc/dbg_sleeper(id)
	sleep(2)
	regress_log("woke", id)

/proc/dbg_time()
	var/t0 = world.time
	var/r0 = world.timeofday
	t0 = t0 // BP:time_stop
	sleep(1)
	text2file("TIME\t[world.time - t0]\t[world.timeofday - r0]\n", "dap_time.txt")
	regress_log("clients", logged_in)

/proc/dbg_spawned(v)
	var/w = v + 1 // BP:spawned
	regress_log("spawned", w)

/proc/dbg_sleepstep()
	var/a = 1 // BP:before_sleep
	sleep(2) // BP:sleep_line
	a = 2 // BP:after_sleep
	regress_log("sleepstep", a)

/mob/Login()
	..()
	logged_in++
	regress_log("login", key ? 1 : 0)

/mob/Logout()
	logged_in--
	regress_log("logout", 1)
	..()

/proc/dbg_command(c)
	switch(c)
		if("outer")
			regress_log("outer", dbg_outer(5))
		if("runtime")
			spawn(0)
				dbg_runtime()
			sleep(2)
			regress_log("runtime", "after")
		if("busy")
			dbg_busy()
		if("sleepstop")
			for(var/i in 1 to 3)
				spawn(0)
					dbg_sleeper(i)
			dbg_time()
		if("spawnbp")
			spawn(1)
				dbg_spawned(41)
			sleep(3)
		if("cond")
			regress_log("cond", dbg_inner(5) + dbg_inner(7))
		if("sleepstep")
			dbg_sleepstep()
		if("reboot")
			world.Reboot()
	regress_log("cmd done", c)

/proc/regress_run()
	while(TRUE)
		if(fexists("cmd.txt"))
			var/c = trimtext(file2text("cmd.txt"))
			fdel("cmd.txt")
			if(c == "quit")
				return
			dbg_command(c)
		sleep(1)
