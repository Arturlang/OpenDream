// A player with a dummy to the east and a table to the west, in a view full of small objects, next to a hole that shows
// the level below. "act WHAT" plays one of the games' animations:
//   body       the attacker lunges with two parallel animate() calls (/tg/ do_attack_animation)
//   vishit     the item over the target, a new atom in its vis_contents (/tg/ animate_attack)
//   imagehit   the same as an image in client.images (TGMC do_item_attack_animation)
//   pick       the item flies from the floor to the player, in the turf's vis_contents (/tg/ do_pickup_animation)
//   drop       the item slides in from the player (/tg/ do_drop_animation)
//   place      the item slides from the player onto the table and turns upright (/tg/ transfer_item_to_turf)
//   turn       the item on the floor turns by 30 degrees, or back
//   spin       it turns until it's stopped
//   blink      an icon that loops, for a second
//   group      a KEEP_TOGETHER thing with an overlay that turns, and something animated in its vis_contents
//   lamp       a lamp next to the player gets brighter and dimmer
//   under      something slides on the level below, seen through the hole
//   wall       a floor tile of the view becomes a wall no one has seen yet, or a floor again
// "later" starts a lunge after half a second, so a film can start first. -D AUTO plays them all in a loop.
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

/turf/hole
	icon = null
	plane = -10

/obj/zholder
	plane = 40
	mouse_opacity = 0

/obj/lamp

/obj/bit
	icon = 'small.dmi'
	icon_state = "bit"
	plane = -4

/obj/tool
	name = "tool"
	icon = 'small.dmi'
	icon_state = "tool"
	plane = -4
	layer = 4

/obj/visual
	mouse_opacity = 0

/obj/table
	icon = 'tiles.dmi'
	icon_state = "table"
	plane = -4

/mob/dummy
	name = "dummy"
	icon = 'tiles.dmi'
	icon_state = "dummy"
	plane = -4

/atom/movable/screen
	screen_loc = "CENTER"
	mouse_opacity = 0

/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER

/atom/movable/screen/plane_master/below
	plane = -113
	render_target = "*below"

/atom/movable/screen/plane_master/hole
	plane = -10
	render_target = "*hole"

/atom/movable/screen/plane_master/floor
	plane = -6
	render_target = "*floor"

/atom/movable/screen/plane_master/game
	plane = -4
	render_target = "*game"

/atom/movable/screen/plane_master/plate
	plane = -1

/atom/movable/screen/plane_master/light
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
	name = "player"
	icon = 'tiles.dmi'
	icon_state = "mob"
	plane = -4
	var/mob/dummy/target
	var/obj/tool/tool
	var/spinning = FALSE
	var/turned = FALSE

/mob/player/Login()
	..()
	loc = locate(26, 20, 2)
	client.fps = 60
	client.screen += list(new /atom/movable/screen/plane_master/below, new /atom/movable/screen/plane_master/hole,
		new /atom/movable/screen/plane_master/floor, new /atom/movable/screen/plane_master/game,
		new /atom/movable/screen/plane_master/plate, relay("*below", -10, 1), relay("*hole", -1, 1),
		relay("*floor", -1, 2), relay("*game", -1, 3))
#ifdef OPENDREAM
	client.screen += new /atom/movable/screen/plane_master/light
#endif
	target = new(locate(27, 20, 2))
	new /obj/table(locate(25, 20, 2))
	tool = new(locate(26, 18, 2))
	world.log << "HITANIM ready"
#ifdef AUTO
	spawn(30)
		while(TRUE) // For filming in BYOND
			for(var/what in list("body", "vishit", "imagehit", "pick", "drop"))
				act(what)
				sleep(6)
#endif

/world/New()
	..()
#ifdef OPENDREAM
	od_light_plane(10, 0.4)
#endif
	for(var/turf/T in block(locate(1, 1, 1), locate(64, 40, 1)))
		new /turf/below(T)
	for(var/turf/T in block(locate(1, 1, 2), locate(64, 40, 2)))
		if(T.y % 8 == 3 && T.x % 10 < 4)
			new /turf/wall(T)
	for(var/turf/T in block(locate(30, 18, 2), locate(33, 21, 2)))
		var/turf/H = new /turf/hole(T)
		H.vis_contents += locate(H.x, H.y, 1)
	for(var/turf/T in block(locate(14, 10, 2), locate(38, 30, 2)))
		if(!istype(T, /turf/floor) || (T.x in 24 to 28) && (T.y in 17 to 23))
			continue
		for(var/i in 1 to 4)
			var/obj/bit/B = new(T)
			B.pixel_x = (i % 2) * 18
			B.pixel_y = round(i / 3) * 18
	for(var/turf/T in block(locate(28, 16, 1), locate(35, 23, 1)))
		new /obj/bit(T)
#ifdef OPENDREAM
	od_light_zlink(2, 1)
	for(var/turf/T in block(locate(30, 18, 2), locate(33, 21, 2)))
		od_light_zopen(T)
	for(var/z in 1 to 2)
		for(var/x = 3 + z, x <= 64, x += 6)
			for(var/y = 2 + z, y <= 40, y += 6)
				var/turf/T = locate(x, y, z)
				if(T.opacity)
					continue
				var/obj/lamp/L = new(T)
				od_set_light(L, 5, 1, z == 2 ? "#FFE0C0" : "#C0D0FF")
#endif

/mob/player/proc/body()
	var/matrix/start = matrix(transform)
	var/matrix/turned = matrix(transform)
	turned.Turn(15)
	animate(src, pixel_x = pixel_x + 8, transform = turned, time = 1, easing = BACK_EASING | EASE_IN, flags = ANIMATION_PARALLEL)
	animate(pixel_x = pixel_x - 8, transform = start, time = 2, easing = SINE_EASING, flags = ANIMATION_PARALLEL)

/proc/flick_visual(atom/movable/over, image/I, time)
	var/obj/visual/V = new
	V.appearance = I
	V.mouse_opacity = 0
	over.vis_contents += V
	spawn(time)
		over.vis_contents -= V
		del(V)
	return V

/mob/player/proc/act(what)
	world.log << "HITANIM start [what]"
	switch(what)
		if("body")
			body()
			sleep(4)
		if("vishit")
			var/image/I = image('small.dmi', icon_state = "tool")
			I.plane = -3
			I.layer = 5
			I.plane = -4
			I.transform *= 0.5
			I.appearance_flags = RESET_COLOR | RESET_TRANSFORM | NO_CLIENT_COLOR | RESET_ALPHA
			var/obj/visual/V = flick_visual(target, I, 10)
			V.pixel_x = -14
			var/matrix/M = matrix()
			animate(V, alpha = 175, transform = M.Scale(0.75), pixel_x = -4, time = 2)
			animate(time = 1)
			animate(alpha = 0, time = 1, easing = CIRCULAR_EASING | EASE_OUT)
			sleep(11)
		if("imagehit")
			var/image/I = image(icon = 'small.dmi', loc = target, icon_state = "tool", layer = 5)
			I.plane = -4
			I.transform *= 0.75
			I.appearance_flags = RESET_COLOR | RESET_TRANSFORM | NO_CLIENT_COLOR | RESET_ALPHA
			I.pixel_x = -16
			client.images += I
			spawn(5)
				client.images -= I
			animate(I, alpha = 175, pixel_x = 0, time = 3)
			sleep(6)
		if("pick")
			var/image/I = image('small.dmi', icon_state = "tool")
			I.plane = -4
			I.layer = 5
			I.transform = I.transform.Scale(0.75)
			var/turf/T = locate(26, 18, 2)
			tool.loc = null
			var/obj/visual/V = flick_visual(T, I, 4)
			var/matrix/M = matrix(V.transform)
			M.Turn(30)
			M.Scale(0.65)
			animate(V, alpha = 175, pixel_y = 64, time = 3, transform = M, easing = CUBIC_EASING)
			animate(alpha = 0, transform = matrix().Scale(0.7), time = 1)
			sleep(6)
		if("drop")
			tool.loc = locate(26, 18, 2)
			var/matrix/M = matrix()
			M.Turn(-30)
			M.Scale(0.7)
			tool.pixel_y = 64
			tool.alpha = 0
			tool.transform = M
			animate(tool, alpha = 255, pixel_y = 0, transform = matrix(), time = 3, easing = CUBIC_EASING)
			sleep(5)
		if("place")
			tool.loc = locate(25, 20, 2)
			tool.pixel_x = 37
			tool.pixel_y = 0
			tool.alpha = 0
			var/matrix/M = matrix()
			M.Turn(30)
			M.Scale(0.7)
			tool.transform = M
			animate(tool, alpha = 255, pixel_x = 5, pixel_y = 3, transform = matrix(), time = 3, easing = CUBIC_EASING)
			sleep(5)
		if("turn")
			turned = !turned
			tool.transform = turned ? turn(matrix(), 30) : matrix()
		if("spin")
			spinning = !spinning
			if(spinning)
				animate(tool, transform = turn(matrix(), 120), time = 3, loop = -1)
				animate(transform = turn(matrix(), 240), time = 3)
				animate(transform = matrix(), time = 3)
			else
				animate(tool, transform = matrix(), time = 0)
		if("blink")
			var/obj/bit/B = new(locate(28, 21, 2))
			B.icon = 'loop.dmi'
			B.icon_state = "blink"
			sleep(10)
			del(B)
		if("group")
			var/obj/bit/B = new(locate(24, 21, 2))
			B.appearance_flags = KEEP_TOGETHER
			B.alpha = 200
			var/image/I = image('small.dmi', icon_state = "blue")
			I.pixel_x = 10
			B.overlays += I
			var/obj/visual/V = new
			V.icon = 'small.dmi'
			V.icon_state = "tool"
			V.plane = -4
			B.vis_contents += V
			animate(B, transform = turn(matrix(), 90), time = 4)
			animate(V, pixel_y = 20, time = 8)
			sleep(9)
			del(V)
			del(B)
		if("lamp")
#ifdef OPENDREAM
			var/obj/lamp/L = new(locate(26, 22, 2))
			for(var/i in 1 to 8)
				od_set_light(L, 4, i / 8, "#FF8060")
				sleep(1)
			del(L)
#endif
		if("under")
			var/obj/bit/B = new(locate(30, 19, 1))
			B.plane = -113
			animate(B, pixel_x = 64, time = 8, loop = -1)
			sleep(9)
			del(B)
		if("wall")
			var/turf/T = locate(23, 20, 2)
			if(T.opacity)
				new /turf/floor(T)
			else
				T = new /turf/wall(T)
				T.name = "wall [world.time]"
	world.log << "HITANIM did [what]"

/mob/player/verb/play(what as text)
	set name = "act"
	set hidden = 1
	act(what)

/// Starts a lunge after half a second, so a film can start first
/mob/player/verb/later()
	set hidden = 1
	spawn(5)
		body()
