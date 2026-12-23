// Lots of engine lights on two linked levels, some of them tied on tile and power. Verbs:
//   blink N:     toggles an opaque obj at 8,11,2 N times, within reach of lamps on both levels
//   lampmove N:  moves the lamp at 14,11,2 east and back N times
//   lampset N:   changes the color of the lamp at 17,5,1 N times
//   lampnew 1/0: creates or deletes a lamp at 4,4,2
//   carry 1/0:   picks up or drops the lamp at 5,8,2
//   takebag 1/0: takes or drops a bag with a lamp inside
//   step_to dir: moves the player
/world
	view = 5
	maxx = 40
	maxy = 20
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

var/obj/block/blinker
var/obj/lamp/mover
var/obj/lamp/setter
var/obj/lamp/fresh
var/obj/lamp/held
var/obj/bag/bag

/obj/bag
	icon = 'tiles.dmi'
	icon_state = "crate"
	plane = -4

/world/New()
	..()
	od_light_plane(10, 0.01)
	od_light_plane(-97, 0.01, 0, 1)
	for(var/turf/T in block(locate(1, 1, 1), locate(40, 20, 1)))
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
	od_light_zlink(2, 1)
	for(var/turf/T in holes)
		od_light_zopen(T)
	// Some walls so that every lamp sees different tiles
	for(var/x in list(3, 13, 21))
		for(var/y in 4 to 6)
			new /turf/wall(locate(x, y, 2))
			new /turf/wall(locate(x + 1, y + 6, 1))
	var/i = 0
	for(var/z in 1 to 2)
		for(var/x = 2, x <= 26, x += 3)
			for(var/y = 2, y <= 17, y += 3)
				if(istype(locate(x, y, z), /turf/wall))
					continue
				var/obj/lamp/L = new(locate(x, y, z))
				i++
				var/colour = list("#FFFFFF", "#FFC080", "#80C0FF", "#C0FF80")[i % 4 + 1]
				od_set_light(L, 3 + i % 3, 1 + (i % 2) * 0.5, colour)
				// Same tile and power but another color, so that sorting them is a tie
				if(i % 7 == 0)
					var/obj/lamp/twin = new(locate(x, y, z))
					od_set_light(twin, 3 + i % 3, 1 + (i % 2) * 0.5, "#FF4040")
	blinker = new(locate(30, 18, 2))
	mover = new(locate(14, 11, 2))
	od_set_light(mover, 4, 1.5, "#FFE0A0")
	setter = new(locate(17, 5, 1))
	od_set_light(setter, 5, 1, "#A0FFA0")
	// Changes its power every frame (opendream.light_anim)
	var/obj/lamp/pulse = new(locate(8, 5, 2))
	od_set_light(pulse, 3, 1, "#FF8040")
	od_light_anim(pulse, "pulse", 1, 0.8)
	held = new(locate(5, 8, 2))
	od_set_light(held, 3, 1, "#FFA0FF")
	// Off screen until the player takes the bag
	bag = new(locate(30, 15, 2))
	var/obj/lamp/inbag = new(bag)
	od_set_light(inbag, 4, 1.2, "#A0FFFF")

/mob/verb/blink(n as num)
	set hidden = 1
	for(var/k in 1 to n)
		blinker.loc = locate(8, 11, 2)
		sleep(1)
		blinker.loc = locate(30, 18, 2)
		sleep(1)
	world.log << "LIGHTCUT blink done"

/mob/verb/lampmove(n as num)
	set hidden = 1
	for(var/k in 1 to n)
		mover.loc = locate(15, 11, 2)
		sleep(1)
		mover.loc = locate(14, 11, 2)
		sleep(1)
	world.log << "LIGHTCUT lampmove done"

/mob/verb/lampset(n as num)
	set hidden = 1
	for(var/k in 1 to n)
		od_set_light(setter, 5, 1, k % 2 ? "#FFA0A0" : "#A0FFA0")
		sleep(1)
	world.log << "LIGHTCUT lampset done"

/mob/verb/lampnew(on as num)
	set hidden = 1
	if(on)
		fresh = new(locate(4, 4, 2))
		od_set_light(fresh, 4, 1, "#FFFFFF")
	else
		del(fresh)
	world.log << "LIGHTCUT lampnew [on]"

/mob/verb/carry(on as num)
	set hidden = 1
	held.loc = on ? src : locate(5, 8, 2)
	world.log << "LIGHTCUT carry [on]"

/mob/verb/takebag(on as num)
	set hidden = 1
	bag.loc = on ? src : locate(30, 15, 2)
	world.log << "LIGHTCUT bag [on]"

/mob/verb/step_to(d as text)
	set hidden = 1
	var/list/dirs = list("north" = NORTH, "south" = SOUTH, "east" = EAST, "west" = WEST)
	step(src, dirs[d])
	world.log << "LIGHTCUT step [d]"
