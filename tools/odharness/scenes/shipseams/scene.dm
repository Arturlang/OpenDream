// OD only: a flying ship of plain white floor (9x9, level 2) over a plain blue host; the player on board at its middle. Any
// other colour inside the ship, or on the host off the ship, is a seam between tiles. Verbs:
//  pose(angle, dx, dy): the ship at 20 + dx, 20 + dy turned by angle.
//  lit(on): engine light on every tile (a wide lamp at the ship's middle, all tiles marked), as /tg/'s static light.
//  out(on): the player on the host 7 tiles west of the ship's middle (1) or on board (0).

#define LIGHTING_PLANE 10

/world
	view = 7
	maxx = 40
	maxy = 40
	maxz = 2
	fps = 20
	turf = /turf/host
	mob = /mob/player

/turf/host
	icon = 'tiles.dmi'
	icon_state = "ship"
	color = "#0000ff"

/turf/ship
	icon = 'tiles.dmi'
	icon_state = "ship"

/mob/player
	icon = null
	see_invisible = 25

/atom/movable/screen/lighting
	plane = LIGHTING_PLANE
	blend_mode = BLEND_MULTIPLY
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"

/obj/lamp

var/datum/od_grid/ship

/world/New()
	..()
	od_light_plane(LIGHTING_PLANE, 0.01)
	od_sight_picture_choice(TRUE)
	__od_level_bounds(2, 16, 16, 24, 24)
	for(var/turf/T in block(locate(16, 16, 2), locate(24, 24, 2)))
		new /turf/ship(T)
	ship = new /datum/od_grid(2, 1)
	ship.collide = FALSE
	ship.place(20, 20, 0)

/mob/player/Login()
	..()
	client.screen += new /atom/movable/screen/lighting
	loc = locate(20, 20, 2)

/mob/verb/pose(angle as num, dx as num, dy as num)
	ship.place(20 + dx, 20 + dy, angle)

/mob/verb/lit(on as num)
	var/static/obj/lamp/lamp
	if(!lamp)
		lamp = new(locate(20, 20, 2))
		for(var/turf/T in world)
			od_light_tile(T, TRUE)
	od_set_light(lamp, on ? 14 : 0, on ? 6 : 0, "#FFFFFF")

/mob/verb/out(on as num)
	loc = on ? locate(13, 20, 1) : locate(20, 20, 2)
