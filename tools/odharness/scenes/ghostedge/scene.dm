// TG-45 (/tg/: a ghost that moves fast sees black at the screen edge it just left). A mob (the eye) moves as a /tg/
// observer: a tile each tick, glide_size 32. The map is lit as /tg/ lights it: a black backdrop on the lighting
// plane, a white lighting object on each turf, the plane multiplies the map. A tile with no lighting object is black.
// -D DARK: no lighting plane (only the turfs: a missing tile is the map's own black).
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

#define LIGHT_PLANE 10

/world
	view = 7
	maxx = 40
	maxy = 40
	maxz = 1
	fps = 20
	loop_checks = 0
	turf = /turf/floor
	mob = /mob/ghost

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "a"

/turf/floor/New()
	..()
	icon_state = ((x + y) % 2) ? "a" : "b"
#ifndef DARK
	new /obj/light(src)
#endif

/obj/light
	icon = 'tiles.dmi'
	icon_state = "white"
	plane = LIGHT_PLANE
	layer = 5
	mouse_opacity = 0

/obj/screen/backdrop
	icon = 'tiles.dmi'
	icon_state = "white"
	color = "#000000"
	screen_loc = "CENTER"
	plane = LIGHT_PLANE
	layer = BACKGROUND_LAYER // below the map's lighting objects, as /tg/'s backdrop
	mouse_opacity = 0

/obj/screen/backdrop/New()
	..()
	transform = matrix(200, 0, 0, 0, 200, 0)

/obj/screen/lighting_master
	screen_loc = "CENTER"
	plane = LIGHT_PLANE
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR
	blend_mode = BLEND_MULTIPLY
	mouse_opacity = 0

/mob/ghost
	icon = 'tiles.dmi'
	icon_state = "white"
	density = 0

/client
	fps = 60

/client/New()
	. = ..()
#ifndef DARK
	screen += new /obj/screen/lighting_master
	screen += new /obj/screen/backdrop
#endif

/mob/ghost/Login()
	..()
	loc = locate(15, 15, 1)
	spawn(10)
		move_loop()

// A tile each tick, as a /tg/ observer with a key held (glide_size 32: a tile a tick): a square of 10 tiles, all four
// ways in 2 s
/mob/ghost/proc/move_loop()
	var/list/dirs = list(EAST, NORTH, WEST, SOUTH)
	var/n = 0
	world.log << "ghostedge moving"
	while(client)
		glide_size = 32
		step(src, dirs[round(n / 10) % 4 + 1])
		n++
		sleep(world.tick_lag)

/client/verb/KeyDown(_key as text)
	set instant = TRUE
	set hidden = TRUE

/client/verb/KeyUp(_key as text)
	set instant = TRUE
	set hidden = TRUE
