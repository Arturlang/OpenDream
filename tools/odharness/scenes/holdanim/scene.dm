// Looping icon states with different delays, in a view that otherwise stands still. The map only has to be drawn when
// one of them shows its next frame.

/world
	view = "13x9"
	maxx = 40
	maxy = 20
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'loops.dmi'
	icon_state = "floor"

/obj/loop
	icon = 'loops.dmi'
	icon_state = "mid"
	var/state = "mid"

/obj/lamp

/mob/player
	icon = 'loops.dmi'
	icon_state = "mob"
	glide_size = 3.2

/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"
	mouse_opacity = 0
	plane = 10
	blend_mode = BLEND_MULTIPLY

var/mob/player/viewer
var/list/loops = list()
var/obj/loop/flicked
var/obj/lamp/lamp

/mob/player/Login()
	..()
	loc = locate(20, 10, 1)
	client.fps = 500
	viewer = src
	flicked = loop("mid", 20, 13)
	loop("mid", 16, 8)
	loop("slow", 18, 8)
	loop("slow", 22, 8)
	loop("uneven", 24, 8)

/proc/loop(state, x, y)
	var/obj/loop/L = new(locate(x, y, 1))
	L.state = state
	L.icon_state = state
	loops += L
	return L

/mob/verb/act(name as text)
	set hidden = 1
	switch(name)
		if("offstep")
			// A new icon_state starts its loop at once, so these three run out of step
			for(var/i in 1 to 3)
				var/obj/loop/L = loop("floor", 15 + i * 2, 12)
				sleep(i * 1.5)
				L.icon_state = "mid"
		if("flick")
			flick("once", flicked)
		if("fast")
			loop("fast", 21, 12)
		if("lit")
			viewer.client.screen += new /atom/movable/screen/plane_master
			od_light_plane(10, 0.2)
			lamp = new(locate(20, 9, 1))
			od_set_light(lamp, 5, 0.8, "#ffd0a0")
			od_light_anim(lamp, "pulse", 0.1, 0.3)
		if("slide")
			animate(flicked, pixel_x = 32, time = 10)
		if("walk")
			for(var/i in 1 to 4)
				viewer.loc = get_step(viewer, EAST)
				sleep(5)
	world.log << "HOLDANIM did [name]"
