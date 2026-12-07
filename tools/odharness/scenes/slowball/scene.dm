// T43 (TGMC: the TE tesla shock rifle's ball is very stuttery). TGMC's projectile_batch_move
// (code/modules/projectiles/projectile.dm) for a slow shot: each time it crosses a turf it moves there, sets
// pixel_x back by the tile it came across, and animates pixel_x to its place in the new turf over the time of the
// move (ANIMATION_END_NOW). animate_movement = NO_STEPS, KEEP_TOGETHER. The ball should glide at an even speed.

#ifndef ANIM_TIME
#define ANIM_TIME 4.5
#endif

/world
	view = 5
	maxx = 15
	maxy = 11
	maxz = 1
	fps = 20

/turf
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/obj/ball
	name = "ball"
	icon = 'tiles.dmi'
	icon_state = "bullet"
	animate_movement = NO_STEPS
	appearance_flags = KEEP_TOGETHER | TILE_BOUND | PIXEL_SCALE | LONG_GLIDE
	invisibility = 101

/proc/fly()
	var/obj/ball/B = new(locate(2, 6, 1))
	B.pixel_x = 16
	B.transform = turn(matrix(), 90)
	B.invisibility = 0
	for(var/i in 1 to 10)
		sleep(4)
		B.loc = locate(B.x + 1, B.y, B.z)
		B.pixel_x = -16
		animate(B, pixel_x = 16, time = ANIM_TIME, flags = ANIMATION_END_NOW)
	del(B)

/mob/Login()
	..()
	loc = locate(7, 6, 1)
	spawn(10)
		while(client)
			fly()
			sleep(10)

#ifdef OVERLAYS
/obj/ball/New()
	..()
	spawn(0)
		var/n = 0
		while(src)
			overlays.Cut()
			overlays += image('tiles.dmi', icon_state = "mob", pixel_y = (n++ % 2))
			sleep(1)
#endif

// The case counts frames: draw at 60, not at world.fps (client.fps 0 means world.fps, as on BYOND)
/client
	fps = 60

// MISC-18: the case also films at other frame caps
/mob/verb/set_fps(n as num)
	client.fps = n
