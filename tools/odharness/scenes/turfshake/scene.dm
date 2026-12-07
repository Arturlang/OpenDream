// T76 (TGMC Ravager rage: the floor around it shakes). rage/action_activate() calls Shake(duration = 1 SECONDS) on
// each turf in range; /atom/proc/Shake (__HELPERS/unsorted.dm) is one animate() of pixel_x/pixel_y with
// ANIMATION_PARALLEL and 49 more steps, each 0.02 SECONDS (0.2 ticks, shorter than a tick). Here the 3x3 turfs
// around 5,5 and a xeno-like obj at 8,5 shake every 2 s (-D ONCE: once, from verb shake).
#define SECONDS *10

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	fps = 20

/client
	fps = 60

/turf/floor
	icon = 'body.dmi'
	icon_state = "floor"

/obj/xeno
	icon = 'body.dmi'
	icon_state = "xeno"

/mob
	invisibility = 101

// __HELPERS/unsorted.dm
/atom/proc/Shake(pixelshiftx = 2, pixelshifty = 2, duration = 2.5 SECONDS, shake_interval = 0.02 SECONDS)
	var/initialpixelx = pixel_x
	var/initialpixely = pixel_y
	animate(src, pixel_x = initialpixelx + rand(-pixelshiftx,pixelshiftx), pixel_y = initialpixelx + rand(-pixelshifty,pixelshifty), time = shake_interval, flags = ANIMATION_PARALLEL)
	for (var/i in 3 to ((duration / shake_interval)))
		animate(pixel_x = initialpixelx + rand(-pixelshiftx,pixelshiftx), pixel_y = initialpixely + rand(-pixelshifty,pixelshifty), time = shake_interval)
	animate(pixel_x = initialpixelx, pixel_y = initialpixely, time = shake_interval)

/proc/shake_all()
	for(var/turf/T in block(locate(4, 4, 1), locate(6, 6, 1)))
		T.Shake(duration = 1 SECONDS)
	for(var/obj/xeno/X in world)
		X.Shake(duration = 1 SECONDS)

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	new /obj/xeno(locate(8, 5, 1))
#ifndef ONCE
	spawn(5)
		while(TRUE)
			shake_all()
			sleep(20)
#endif

/mob/verb/shake()
	shake_all()
