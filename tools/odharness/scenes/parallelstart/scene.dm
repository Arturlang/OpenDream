// ANIMATION_PARALLEL starts a new sequence beside the running one, from the vars as they are at the call. The
// crate turns for ever; every 4 s its pixel_x is set to 0 and, in the same tick, it slides 16 px to the right in
// 1 s as a parallel animation. OD drew no slide: each step took every var that differed from the base as its
// own, so the turn (started at pixel_x 0) held pixel_x; and the parallel step started from the old pixel_x 16.
/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1

/turf
	icon = 'tiles.dmi'
	icon_state = "floor"

/obj/crate
	name = "crate"
	icon = 'tiles.dmi'
	icon_state = "crate"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/Login()
	..()
	loc = locate(3, 2, 1)
	var/obj/crate/C = new(locate(3, 3, 1))
	animate(C, transform = matrix(90, MATRIX_ROTATE), time = 400, loop = -1)
	spawn(0)
		while(TRUE)
			sleep(20)
			C.pixel_x = 0
			animate(C, pixel_x = 16, time = 10, flags = ANIMATION_PARALLEL)
			sleep(20)

// The case counts frames: draw at 60, not at world.fps (client.fps 0 means world.fps, as on BYOND)
/client
	fps = 60
