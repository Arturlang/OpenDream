// T33 (TGMC Sulaco: a light stripe by the hull flickers while the player walks). TGMC's landing lights
// (/obj/machinery/landinglight) are on FLOOR_PLANE at layer 2.75, not at TOPDOWN_LAYER as the floors (10002) and the
// turf decals (10004) there. Column 3: a lamp (cyan) on each floor; column 5: a decal (yellow) on each floor. The mob
// walks north and south all the time.
#define TOPDOWN_LAYER 10000
#define FLOOR_PLANE -6
#define GAME_PLANE -4

/world
	view = 5
	maxx = 11
	maxy = 21
	maxz = 1
	fps = 20
	map_format = SIDE_MAP
	turf = /turf/floor
	mob = /mob/walker

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = FLOOR_PLANE
	layer = 2 + TOPDOWN_LAYER

/obj/lamp
	icon = 'tiles.dmi'
	icon_state = "lamp"
	plane = FLOOR_PLANE
	layer = 2.75

/obj/decal
	icon = 'tiles.dmi'
	icon_state = "decal"
	plane = FLOOR_PLANE
	layer = 4 + TOPDOWN_LAYER

/mob/walker
	name = "walker"
	icon = 'tiles.dmi'
	icon_state = "mob"
	plane = GAME_PLANE
	layer = 4
	glide_size = 8

/mob/walker/Login()
	..()
	loc = locate(6, 6, 1)
	spawn(1)
		while(src)
			for(var/i in 1 to 8)
				step(src, NORTH)
				sleep(4)
			for(var/i in 1 to 8)
				step(src, SOUTH)
				sleep(4)

/world/New()
	..()
	for(var/y in 1 to 21)
		new /obj/lamp(locate(3, y, 1))
		new /obj/decal(locate(5, y, 1))
		if(y % 3 == 0) // so frames of a scroll differ
			new /obj/decal(locate(8, y, 1))
