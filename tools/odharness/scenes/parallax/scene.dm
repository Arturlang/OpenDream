#define PLANE_SPACE -21
#define APPEARANCE_UI (RESET_COLOR|RESET_TRANSFORM|NO_CLIENT_COLOR|PIXEL_SCALE)
#define PLANE_SPACE_PARALLAX -20

/world
	view = "15x15"
	maxx = 30
	maxy = 30
	maxz = 1
	turf = /turf/space
	mob = /mob/viewer
	icon_size = 32

/turf/space
	icon = 'tiles.dmi'
	icon_state = "white"
	plane = PLANE_SPACE

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/obj/plane_space
	appearance_flags = PLANE_MASTER
	plane = PLANE_SPACE
	screen_loc = "CENTER"
	color = list(0,0,0,0, 0,0,0,0, 0,0,0,0, 1,1,1,1, 0,0,0,0)

/obj/plane_parallax
	appearance_flags = PLANE_MASTER
	plane = PLANE_SPACE_PARALLAX
	blend_mode = BLEND_MULTIPLY
	screen_loc = "CENTER"

/obj/parallax_home
	blend_mode = BLEND_ADD
	plane = PLANE_SPACE_PARALLAX
	screen_loc = "CENTER-7,CENTER-7"

/obj/parallax_layer
	icon = 'parallax.dmi'
	icon_state = "layer1"
#ifdef NO_KT
	appearance_flags = APPEARANCE_UI
#else
	appearance_flags = APPEARANCE_UI | KEEP_TOGETHER
#endif
	blend_mode = BLEND_ADD
	plane = PLANE_SPACE_PARALLAX

/obj/parallax_layer/New()
	..()
	// update_o() for a 15x15 view: a 5x5 grid of 480px tiles minus the centre
	for(var/x in -2 to 2)
		for(var/y in -2 to 2)
			if(x == 0 && y == 0)
				continue
			var/mutable_appearance/tile = new
			tile.plane = FLOAT_PLANE
			tile.layer = FLOAT_LAYER
			tile.icon = icon
			tile.icon_state = icon_state
#ifdef USE_PIXEL_XY
			tile.pixel_x = 480 * x
			tile.pixel_y = 480 * y
#else
			tile.pixel_w = 480 * x
			tile.pixel_z = 480 * y
#endif
			overlays += tile
	pixel_w = -137
	pixel_z = -91

/mob/viewer/Login()
	..()
#ifdef CLIENT_FPS
	client.fps = CLIENT_FPS
#endif
	loc = locate(15, 15, 1)
	// floor in the bottom-right quadrant so both space and non-space are on screen
	for(var/turf/T in block(locate(15, 1, 1), locate(30, 14, 1)))
		new /turf/floor(T)
	var/obj/parallax_home/home = new
	home.vis_contents += new /obj/parallax_layer
	client.screen += list(new /obj/plane_space, new /obj/plane_parallax, home)

#ifdef SCROLL
// TGMC update_parallax(): each move animates the layers' pixel_w/pixel_z by the move
/mob/viewer/Login()
	..()
	spawn(5)
		var/obj/parallax_home/home = locate() in client.screen
		var/obj/parallax_layer/L = home.vis_contents[1]
		while(client)
#ifdef SET_ONLY
			L.pixel_w -= 32
#else
			animate(L, pixel_w = L.pixel_w - 32, time = 2)
#endif
			sleep(2)
#endif

#ifdef TRANSIT
// TGMC set_parallax_movedir(NORTH) at a shuttle launch, then update_parallax_motionblur() after the wind-up
// (layer speed 1, PARALLAX_LOOP_TIME 25)
/mob/viewer/Login()
	..()
	spawn(10)
		var/obj/parallax_home/home = locate() in client.screen
		var/obj/parallax_layer/L = home.vis_contents[1]
#ifndef TRANSIT_T
#define TRANSIT_T 480
#endif
		var/matrix/new_transform = matrix(1, 0, 0, 0, 1, TRANSIT_T)
		var/scaled_time = 25
		L.transform = new_transform
#ifdef TRANSIT_STATIC
		var/matrix/M = L.transform
		world.log << "TRANSIT transform [M.a] [M.b] [M.c] [M.d] [M.e] [M.f]"
		return
#endif
		animate(L, transform = matrix(), time = scaled_time, easing = QUAD_EASING | EASE_IN)
		animate(transform = new_transform, time = 0)
		animate(transform = matrix(), time = scaled_time / 2)
		sleep(scaled_time)
		animate(L, transform = new_transform, time = 0, loop = -1, flags = ANIMATION_END_NOW)
		animate(transform = matrix(), time = scaled_time / 2)
#endif

#ifdef PLANET
// T47: TGMC's planet layer (BLEND_OVERLAY, speed 3) loops as the others, and on_z_change() sets its
// invisibility to 101 off the main ship (a TAD in transit). It must not be drawn then.
/obj/parallax_layer/planet
	icon_state = "planet"
	blend_mode = BLEND_OVERLAY
	layer = 30

/mob/viewer/Login()
	..()
	spawn(10)
		var/obj/parallax_home/home = locate() in client.screen
		var/obj/parallax_layer/planet/P = new
		home.vis_contents += P
		sleep(10) // shown on the ship first
		// As the TAD's launch: on_z_change() hides it, and set_parallax_movedir() starts the scroll, then the
		// motion blur loop. -D PLANET_LATE: hidden after the animate() calls, in the same tick.
#if !defined(PLANET_VISIBLE) && !defined(PLANET_LATE)
		P.invisibility = 101
#endif
		var/matrix/new_transform = matrix(1, 0, 0, 0, 1, 480)
		var/scaled_time = 25 / 3
		P.transform = new_transform
		animate(P, transform = matrix(), time = scaled_time, easing = QUAD_EASING | EASE_IN)
		animate(transform = new_transform, time = 0)
		animate(transform = matrix(), time = scaled_time / 2)
#ifdef PLANET_LATE
		P.invisibility = 101
#endif
		sleep(scaled_time)
		animate(P, transform = new_transform, time = 0, loop = -1, flags = ANIMATION_END_NOW)
		animate(transform = matrix(), time = scaled_time / 2)
#endif

// The case counts frames: draw at 60, not at world.fps (client.fps 0 means world.fps, as on BYOND)
/client
	fps = 60
