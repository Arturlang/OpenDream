// The Any macro sends KeyDown; D steps east and A west at once, with a TGMC-like glide (one tile in 4 ticks).
// The client case times the key to the first frame where the mob has moved.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 4
	maxx = 15
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/walker

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/walker
	name = "walker"
	icon = 'tiles.dmi'
	icon_state = "white"
	glide_size = 8

/mob/walker/Login()
	..()
	loc = locate(7, 5, 1)
	// A still eye: the mob moves on the screen
	client.perspective = EYE_PERSPECTIVE
	client.eye = new /obj(locate(7, 5, 1))

/client/verb/KeyDown(_key as text)
	set instant = TRUE
	set hidden = TRUE
	switch(_key)
		if("D")
			step(mob, EAST)
		if("A")
			step(mob, WEST)

/client/verb/KeyUp(_key as text)
	set instant = TRUE
	set hidden = TRUE

// The case counts frames: draw at 60, not at world.fps (client.fps 0 means world.fps, as on BYOND)
/client
	fps = 60
