// PERF-19: an opaque movable's move marks sight and light only when its old or new tile is one they read (the sight
// tiles; each light layer's tiles, x/y on any level). /tg/: the server's PVS takes far doors out of view and back many
// times a second; each move rebuilt the light field at a multi-z hole. Scene: zholes' hole and light planes, engine
// light on both levels linked (od_light_zlink), player at 6,8,2, view 5 (tiles 1..11, 3..13), 32 px tiles.
//   far N:   opaque objs at 28,8 on both levels go to nullspace and back N times (outside all light and sight)
//   b2 in/out: an opaque obj at 10,13,2 between the lamp at 13,13,2 (off screen) and the seen tile 9,13
//   b1 in/out: an opaque obj at 10,8,1 between the lamp at 11,8,1 and the hole tile 9,8 (level below)
//   wall far|near 1/0: the turf at 36,12,2 (far) or 10,11,2 (on screen, in the upper lamp's reach) made a wall
//   mid in/out: an opaque obj at 22,3,2: in the light's tile box, past every source's reach (no scan)
//   lamp3 1/0: a lamp at 19,3,2 whose reach takes 22,3: the tile the mid obj made stale is read again
// (The client's light takes opaque movables from the entities in view only: one off screen casts no shadow.)
/world
	view = 5
	maxx = 40
	maxy = 15
	maxz = 2
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = -6

/turf/wall
	icon = 'tiles.dmi'
	icon_state = "crate"
	plane = -6
	opacity = 1

/turf/below
	icon = 'tiles.dmi'
	icon_state = "below"
	plane = -113

/turf/hole
	icon = null
	plane = -10

/obj/zholder
	plane = 40
	mouse_opacity = 0

/obj/block
	icon = 'tiles.dmi'
	icon_state = "crate"
	plane = -4
	opacity = 1

/obj/block/low
	plane = -111

/obj/lamp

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

/atom/movable/screen/plane_master/light1
	plane = -97
	blend_mode = BLEND_MULTIPLY
	render_target = "*light1"

/atom/movable/screen/plane_master/light0
	plane = 10
	blend_mode = BLEND_MULTIPLY

/atom/movable/screen/relay
	screen_loc = "1,1"
	appearance_flags = PASS_MOUSE | NO_CLIENT_COLOR | KEEP_TOGETHER

/proc/relay(source, plane, layer)
	var/atom/movable/screen/relay/R = new
	R.render_source = source
	R.plane = plane
	R.layer = layer
	return R

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"
	plane = -4

/mob/player/Login()
	..()
	loc = locate(6, 8, 2)
	client.fps = 60
	var/atom/movable/screen/relay/L = relay("*light1", -108, 3)
	L.blend_mode = BLEND_MULTIPLY
	client.screen += list(new /atom/movable/screen/plane_master/floor1, new /atom/movable/screen/plane_master/game1,
		new /atom/movable/screen/plane_master/plate1, new /atom/movable/screen/plane_master/tfloor0,
		new /atom/movable/screen/plane_master/floor0, new /atom/movable/screen/plane_master/game0,
		new /atom/movable/screen/plane_master/plate0, new /atom/movable/screen/plane_master/light1,
		new /atom/movable/screen/plane_master/light0,
		relay("*floor1", -108, 1), relay("*game1", -108, 2), relay("*plate1", -10, 1),
		relay("*tfloor0", -1, 1), relay("*floor0", -1, 2), relay("*game0", -1, 3), L)

var/obj/block/far2
var/obj/block/low/far1
var/obj/block/b2
var/obj/block/low/b1
var/obj/block/mid
var/obj/lamp/lamp3

/world/New()
	..()
	od_light_plane(10, 0.01)
	od_light_plane(-97, 0.01, 0, 1)
	for(var/turf/T in block(locate(1, 1, 1), locate(40, 15, 1)))
		new /turf/below(T)
	var/list/holes = block(locate(9, 7, 2), locate(11, 9, 2))
	for(var/turf/T in holes)
		new /turf/hole(T)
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
#ifndef NOLINK
	od_light_zlink(2, 1)
	for(var/turf/T in holes)
		od_light_zopen(T)
#endif
	var/obj/lamp/L2 = new(locate(13, 13, 2))
	od_set_light(L2, 6, 2, "#FFFFFF")
	var/obj/lamp/L1 = new(locate(11, 8, 1))
	od_set_light(L1, 6, 2, "#FFFFFF")
	far2 = new(locate(28, 8, 2))
	far1 = new(locate(28, 8, 1))
	b2 = new(locate(30, 3, 2))
	b1 = new(locate(30, 3, 1))
	mid = new(locate(30, 4, 2))
	lamp3 = new(locate(19, 3, 2))

/mob/verb/far(n as num)
	set hidden = 1
	for(var/i in 1 to n)
		far2.loc = null
		far1.loc = null
		sleep(1)
		far2.loc = locate(28, 8, 2)
		far1.loc = locate(28, 8, 1)
		sleep(1)
	world.log << "FARMARKS far done"

/mob/verb/b2(state as text)
	set hidden = 1
	b2.loc = state == "in" ? locate(10, 13, 2) : locate(30, 3, 2)
	world.log << "FARMARKS b2 [state]"

/mob/verb/wall(where as text, on as num)
	set hidden = 1
	var/turf/T = where == "far" ? locate(36, 12, 2) : locate(10, 11, 2)
	if(on)
		new /turf/wall(T)
	else
		new /turf/floor(T)
	world.log << "FARMARKS wall [where] [on]"

// A mark in the light's tile box past every source's reach, then a lamp that reaches that tile
/mob/verb/mid(state as text)
	set hidden = 1
	mid.loc = state == "in" ? locate(22, 3, 2) : locate(30, 4, 2)
	world.log << "FARMARKS mid [state]"

/mob/verb/lamp3(on as num)
	set hidden = 1
	od_set_light(lamp3, on ? 6 : 0, on ? 2 : 0, "#FFFFFF")
	world.log << "FARMARKS lamp3 [on]"

/mob/verb/b1(state as text)
	set hidden = 1
	b1.loc = state == "in" ? locate(10, 8, 1) : locate(30, 3, 1)
	world.log << "FARMARKS b1 [state]"
