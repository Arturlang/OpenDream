// TG-43: /tg/'s multi-z hole. Level 2 has a 3x3 hole of open turfs at 9-11,7-9; each shows the turf below in its
// vis_contents. As tg's z pillars do, the turfs below the 8 neighbours of each hole turf are shown too, by holder objs
// on the solid turfs above them. The level below is on its own planes (tg's plane offset 1: -113 floor, -111 game),
// each with a plane master that relays into a lower plate (-108, a colour filter), which relays into the transparent
// floor plane (-10) of the level above. Below: a red floor, a green crate and an animated vent (frames are drawn).
// A screen obj on plane -204 fills a render target and has no plane master there (tg has such a plane).
// Player at 6,8,2; view 5.
/world
	view = 5
	maxx = 15
	maxy = 15
	maxz = 2
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = -6

/turf/below
	icon = 'tiles.dmi'
	icon_state = "below"
	plane = -113

/turf/hole
	icon = null
	plane = -10

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "crate"
	plane = -111

/obj/vent
	icon = 'tiles.dmi'
	icon_state = "vent"
	plane = -111

/obj/zholder
	plane = 40
	mouse_opacity = 0

/atom/movable/screen
	screen_loc = "CENTER"
	mouse_opacity = 0

/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER

/atom/movable/screen/plane_master/floor1
	plane = -113
	render_target = "*floor1"

/atom/movable/screen/plane_master/game1
	plane = -111
	render_target = "*game1"

/atom/movable/screen/plane_master/plate1
	plane = -108
	render_target = "*plate1"

/atom/movable/screen/plane_master/plate1/New()
	..()
	filters += filter(type = "color", color = list(0.8,0,0, 0,0.8,0, 0,0,0.8))
#ifdef BLUR
	// A spread of 4 px: the ring next to the hole must be drawn
	filters += filter(type = "blur", size = 1)
#endif

// -D SCALE: tg's multi-z scale of the level below (0.965 a level)
#ifdef SCALE
/atom/movable/screen/plane_master/floor1/New()
	..()
	transform = matrix(0.965, 0, 0, 0, 0.965, 0)

/atom/movable/screen/plane_master/game1/New()
	..()
	transform = matrix(0.965, 0, 0, 0, 0.965, 0)
#endif

/atom/movable/screen/plane_master/tfloor0
	plane = -10
	render_target = "*tfloor0"

/atom/movable/screen/plane_master/floor0
	plane = -6
	render_target = "*floor0"

/atom/movable/screen/plane_master/game0
	plane = -4
	render_target = "*game0"

/atom/movable/screen/plane_master/plate0
	plane = -1

/atom/movable/screen/relay
	screen_loc = "1,1"
	appearance_flags = PASS_MOUSE | NO_CLIENT_COLOR | KEEP_TOGETHER

/atom/movable/screen/maskholder
	icon = 'tiles.dmi'
	icon_state = "mask"
	plane = -204
	render_target = "*maskholder"

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"
	plane = -4

// -D EMPTYFX: plane masters with nothing on them and a filter each (tg's runechat plane: an outline). Each filter
// makes nothing from nothing, so the plane is skipped as empty; but "tint" has a colour matrix with a constant row:
// it tints the whole view and must be drawn.
/atom/movable/screen/plane_master/fx
	plane = 34

/atom/movable/screen/plane_master/fx/proc/with(type, p)
	plane = p
	switch(type)
		if("outline")
			filters += filter(type = "outline", size = 2, color = "#04080F20")
		if("shadow")
			filters += filter(type = "drop_shadow", x = 0, y = -2, size = 4, color = "#04080FAA")
		if("blur")
			filters += filter(type = "blur", size = 2)
		if("matrix")
			filters += filter(type = "color", color = list(0.5,0,0, 0,0.5,0, 0,0,0.5))
		if("tint")
			filters += filter(type = "color", color = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, 0.2,0,0,0.3))
	return src

/proc/relay(source, plane, layer)
	var/atom/movable/screen/relay/R = new
	R.render_source = source
	R.plane = plane
	R.layer = layer
	return R

/mob/player/Login()
	..()
	loc = locate(6, 8, 2)
	client.fps = 60
	client.screen += list(new /atom/movable/screen/plane_master/floor1, new /atom/movable/screen/plane_master/game1,
		new /atom/movable/screen/plane_master/plate1, new /atom/movable/screen/plane_master/tfloor0,
		new /atom/movable/screen/plane_master/floor0, new /atom/movable/screen/plane_master/game0,
		new /atom/movable/screen/plane_master/plate0, new /atom/movable/screen/maskholder,
		relay("*floor1", -108, 1), relay("*game1", -108, 2), relay("*plate1", -10, 1),
		relay("*tfloor0", -1, 1), relay("*floor0", -1, 2), relay("*game0", -1, 3))
#ifdef EMPTYFX
	var/atom/movable/screen/plane_master/fx/F
	F = new
	client.screen += F.with("outline", 34)
	F = new
	client.screen += F.with("shadow", 35)
	F = new
	client.screen += F.with("blur", 36)
	F = new
	client.screen += F.with("matrix", 37)
	F = new
	client.screen += F.with("tint", 38)
#endif

// -D LIGHT (MISC-60): engine light on both levels, each on its own light plane as tg's plane offsets (level 1: -97,
// multiplied into the lower plate; level 2: 10), a lamp below the hole. The level below must keep its light while the
// turf sprite lists are kept from frame to frame.
#ifdef LIGHT
/atom/movable/screen/plane_master/light1
	plane = -97
	blend_mode = BLEND_MULTIPLY
	render_target = "*light1"

/atom/movable/screen/plane_master/light0
	plane = 10
	blend_mode = BLEND_MULTIPLY

/obj/lamp

/mob/player/Login()
	..()
	var/atom/movable/screen/relay/R = relay("*light1", -108, 3)
	R.blend_mode = BLEND_MULTIPLY
	client.screen += list(new /atom/movable/screen/plane_master/light1, new /atom/movable/screen/plane_master/light0, R)
#endif

/world/New()
	..()
#ifdef LIGHT
	od_light_plane(10, 0.01)
	od_light_plane(-97, 0.01, 0, 1)
	var/obj/lamp/L = new(locate(10, 8, 1))
	od_set_light(L, 4, 1, "#FFFFFF")
#endif
	for(var/turf/T in block(locate(1, 1, 1), locate(15, 15, 1)))
		new /turf/below(T)
	new /obj/crate(locate(10, 8, 1))
	new /obj/vent(locate(9, 7, 1))
	var/list/holes = block(locate(9, 7, 2), locate(11, 9, 2))
	for(var/turf/T in holes)
		new /turf/hole(T)
	// The pillar: each turf below the hole and its neighbours is shown once, by the turf above it
	var/list/shown = list()
	for(var/turf/H in holes)
		for(var/turf/B in range(1, locate(H.x, H.y, 1)))
			if(B in shown)
				continue
			shown += B
			var/turf/above = locate(B.x, B.y, 2)
			if(istype(above, /turf/hole))
				above.vis_contents += B
			else
				var/obj/zholder/Z = new(above)
				Z.vis_contents += B
