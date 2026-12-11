// PERF-12: two ticks of about 0.6 s of DM work 0.2 s apart (/proc/slowtick_spin under
// /datum/controller/subsystem/stalltest/fire, as /tg/'s MC runs a subsystem), a z level added before them, and a
// forced gen2 GC after. The server logs a "Slow tick" line (at most one per 5 s), writes both to the stall file
// (opendream.stall_log_dir), a line for the GC, and health lines (opendream.health_log_secs).
// Client cases slowtick, stallfile, gclog, healthlog read them.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/datum/controller/subsystem/stalltest/proc/fire()
	slowtick_spin(world.timeofday)

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	spawn(20)
		world.maxz = 2
		slowtick_outer()
		sleep(2)
		slowtick_outer()
		sleep(2)
		__od_gc_heap()
		world.log << "SLOWTICK gc"

/proc/slowtick_outer()
	world.log << "SLOWTICK start"
	var/datum/controller/subsystem/stalltest/S = new
	S.fire()
	world.log << "SLOWTICK end"

/proc/slowtick_spin(start)
	var/x = 0
	// About 0.6 s: world.timeofday counts tenths of a second
	while(world.timeofday - start < 6)
		for(var/i in 1 to 1000)
			x += i % 7
	return x
