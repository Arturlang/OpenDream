// PERF-12: one tick of about 0.6 s of DM work (/proc/slowtick_spin under /proc/slowtick_outer). The server logs a
// "Slow tick" line with the tick's parts and the DM procs sampled in it. Client case slowtick reads it.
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

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	spawn(20)
		slowtick_outer()

/proc/slowtick_outer()
	world.log << "SLOWTICK start"
	slowtick_spin(world.timeofday)
	world.log << "SLOWTICK end"

/proc/slowtick_spin(start)
	var/x = 0
	// About 0.6 s: world.timeofday counts tenths of a second
	while(world.timeofday - start < 6)
		for(var/i in 1 to 1000)
			x += i % 7
	return x
