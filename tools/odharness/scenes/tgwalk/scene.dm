// TG-3 (/tg/: movement feels stuttery). A mob walks east and west on its own with /tg/'s glide: a step each 3 ticks
// at world.fps 20, glide_size 32 / 3 (DELAY_TO_GLIDE_SIZE of a 1.5 ds move delay). The eye is the mob.
// -D UNEVEN: steps 2 and 4 ticks apart, glide still for 3 (a step comes with a third of the glide left).
// -D JITTER: each tick burns 0-30 ms of CPU after the step, so the tick's update goes out late by a random time.
// -D ALTLATE: every other step's tick burns 20 ms: steps reach the client 170 and 130 ms apart (client case tgwalk).
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 7
	maxx = 80
	maxy = 15
	maxz = 1
	fps = 20
	loop_checks = 0
	turf = /turf/floor
	mob = /mob/walker

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "a"

/turf/floor/New()
	..()
	icon_state = (x % 2) ? "a" : "b"

/mob/walker
	icon = 'tiles.dmi'
	icon_state = "white"
	appearance_flags = LONG_GLIDE

/client
	fps = 60

/mob/walker/Login()
	..()
	loc = locate(10, 8, 1)
	spawn(10)
		walk_loop()
#ifdef JITTER
	spawn(0)
		burn_loop()
#endif

/mob/walker/proc/walk_loop()
	var/d = EAST
	var/n = 0
	while(client)
		var/ticks = 3
#ifdef UNEVEN
		ticks = (n % 2) ? 4 : 2
#endif
		n++
		glide_size = 32 / 3
		step(src, d)
#ifdef ALTLATE
		// Every other step's tick goes out 20 ms late (as /tg/'s busy ticks on OD): steps come 170 and 130 ms apart
		if(n % 2)
			burn(40)
#endif
		if(x >= 70)
			d = WEST
		else if(x <= 10)
			d = EAST
		sleep(ticks * world.tick_lag)

/proc/burn_loop()
	while(TRUE)
		burn(rand(0, 60))
		sleep(world.tick_lag)

/// Busy wait: PERCENT more of the tick used
/proc/burn(percent)
	var/until = world.tick_usage + percent
	while(world.tick_usage < until)
		pass()

/proc/pass()
	return

/client/verb/KeyDown(_key as text)
	set instant = TRUE
	set hidden = TRUE

/client/verb/KeyUp(_key as text)
	set instant = TRUE
	set hidden = TRUE

/client/verb/set_fps(n as num)
	set name = "set-fps"
	fps = n
