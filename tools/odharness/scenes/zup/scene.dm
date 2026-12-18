// A level change with plane masters in an animation (/tg/ at each z change). Two levels linked (od_light_zlink) with
// a 4x4 hole at 30-33,18-21 on level 2 that shows level 1; lamps every 6 tiles on both levels; an obj on every turf
// (more than the enter budget of a state). Player at 26,20,1, view 19x15.
// Verb zgo Z: the player goes to 26,20,Z; each plane master gets an animate() to the look it has and, while that
// runs, a new screen_loc (a sprite state with the same look id).
/world
	view = "19x15"
	maxx = 64
	maxy = 40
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

/turf/below/wall
	icon_state = "crate"
	opacity = 1

/turf/hole
	icon = null
	plane = -10

/obj/zholder
	plane = 40
	mouse_opacity = 0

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
	glide_size = 6.4

/mob/player/Login()
	..()
	loc = locate(26, 20, 1)
	client.fps = 120
	var/atom/movable/screen/relay/L = relay("*light1", -108, 3)
	L.blend_mode = BLEND_MULTIPLY
	client.screen += list(new /atom/movable/screen/plane_master/floor1, new /atom/movable/screen/plane_master/game1,
		new /atom/movable/screen/plane_master/plate1, new /atom/movable/screen/plane_master/tfloor0,
		new /atom/movable/screen/plane_master/floor0, new /atom/movable/screen/plane_master/game0,
		new /atom/movable/screen/plane_master/plate0, new /atom/movable/screen/plane_master/light1,
		new /atom/movable/screen/plane_master/light0,
		relay("*floor1", -108, 1), relay("*game1", -108, 2), relay("*plate1", -10, 1),
		relay("*tfloor0", -1, 1), relay("*floor0", -1, 2), relay("*game0", -1, 3), L)

/world/New()
	..()
	od_light_plane(10, 0.01)
	od_light_plane(-97, 0.01, 0, 1)
	for(var/turf/T in block(locate(1, 1, 1), locate(64, 40, 1)))
		if(T.x % 9 == 4 && T.y % 7 < 3)
			new /turf/below/wall(T)
		else
			new /turf/below(T)
	for(var/turf/T in block(locate(1, 1, 2), locate(64, 40, 2)))
		if(T.y % 8 == 3 && T.x % 10 < 4)
			new /turf/wall(T)
	var/list/holes = block(locate(30, 18, 2), locate(33, 21, 2))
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
	od_light_zlink(2, 1)
	for(var/turf/T in holes)
		od_light_zopen(T)
	for(var/z in 1 to 2)
		for(var/x = 3 + z, x <= 64, x += 6)
			for(var/y = 2 + z, y <= 40, y += 6)
				var/turf/T = locate(x, y, z)
				if(T.opacity)
					continue
				var/obj/lamp/L = new(T)
				od_set_light(L, 5, 1, z == 2 ? "#FFE0C0" : "#C0D0FF")
		for(var/turf/T in block(locate(1, 1, z), locate(64, 40, z)))
			if(!T.opacity)
				new /obj/thing(T)

/obj/thing
	icon = 'tiles.dmi'
	icon_state = "mob"
	mouse_opacity = 0

var/zgo_count = 0

/mob/verb/zgo(z as num)
	set hidden = 1
	usr.loc = locate(26, 20, z)
	zgo_count++
	var/list/masters = list()
	for(var/atom/movable/screen/plane_master/M in usr.client.screen)
		masters += M
		animate(M, alpha = 255, time = 10)
	sleep(2)
	for(var/atom/movable/screen/plane_master/M in masters)
		M.screen_loc = "CENTER:[zgo_count]"
	world.log << "ZUP at [z]"
