// TGMC floor decals (oil, blood: /obj/effect/decal/cleanable) flickered while the player walked (case "decalflicker").
// TGMC gives blood and oil a random turn (update_icon_state); a turned or scaled sprite is drawn with bilinear
// filtering. OD drew the map at the eye's place to a fraction of a pixel during a glide, so each frame such a sprite
// was sampled at another sub-pixel place and its edges changed. BYOND scrolls the map in whole pixels.
// SIDE_MAP, floors and decals on FLOOR_PLANE with TOPDOWN_LAYER layers as TGMC sets them. Decals: one plain, two
// turned on one turf, a turned one with an offset over the next turf, a turned turf overlay. Magenta marks (no
// transform) let the case find the scroll of each frame. The mob walks east and west all the time.
#define TOPDOWN_LAYER 10000
#define FLOOR_PLANE -6
#define GAME_PLANE -4

/world
	view = 5
	maxx = 21
	maxy = 11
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

/obj/decal
	icon = 'tiles.dmi'
	plane = FLOOR_PLANE
	layer = 21 + TOPDOWN_LAYER
	mouse_opacity = 0

/obj/decal/New(loc, state, px, py, angle, scale = 0.75)
	..()
	icon_state = state
	name = "[state]_[x]_[y]"
	pixel_x = px
	pixel_y = py
	if(angle || scale != 1)
		var/matrix/M = matrix(scale, 0, 0, 0, scale, 0)
		M.Turn(angle)
		transform = M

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
	spawn(10)
		while(src)
			for(var/i in 1 to 8)
				step(src, EAST)
				sleep(4)
			for(var/i in 1 to 8)
				step(src, WEST)
				sleep(4)

/world/New()
	..()
	for(var/x in 2 to 20 step 2)
		for(var/y in 2 to 10 step 2)
			new /obj/decal(locate(x, y, 1), "red", 0, 0, 0, 1)
			new /obj/decal(locate(x, y, 1), "green", 6, 6, 30 + x * 7)
			new /obj/decal(locate(x + 1, y, 1), "blue", -14, -11, 45 + y * 5)
			new /obj/decal(locate(x, y + 1, 1), "mark", 8, 8, 0, 1)
			var/turf/T = locate(x + 1, y + 1, 1)
			var/image/I = image('tiles.dmi', icon_state = "yellow", layer = 21 + TOPDOWN_LAYER)
			I.plane = FLOOR_PLANE
			var/matrix/M = matrix(0.5, 0, 0, 0, 0.5, 0)
			M.Turn(20)
			I.transform = M
			T.overlays += I
