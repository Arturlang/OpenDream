// Plane masters that only filter their plane, one per filter, each shown by a relay. And atoms with a render_target,
// most of them like /tg/'s firelocks (no "*") and hologram parts ("*"), some that change.

/world
	view = 7
	maxx = 15
	maxy = 15
	maxz = 1
	turf = /turf/floor
	fps = 20
	mob = /mob/player

/turf/floor
	icon = 'icons.dmi'
	icon_state = "floor"

/obj/thing
	icon = 'icons.dmi'
	icon_state = "mob"

/obj/thing/New(loc, new_state, new_plane = 0)
	..()
	icon_state = new_state
	plane = new_plane

/atom/movable/screen
	screen_loc = "CENTER"
	mouse_opacity = 0

/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER

/atom/movable/screen/plane_master/New(loc, new_plane, target)
	..()
	plane = new_plane
	render_target = target

/atom/movable/screen/relay
	screen_loc = "SOUTHWEST"
	plane = 90
	blend_mode = BLEND_OVERLAY

/atom/movable/screen/relay/New(loc, source, new_layer)
	..()
	render_source = source
	layer = new_layer

/mob/player
	icon = 'icons.dmi'
	icon_state = "mob"

var/mob/player/viewer
var/obj/thing/changing
var/obj/thing/changing_too
var/list/targets = list()
var/shown = 0

/mob/player/Login()
	..()
	loc = locate(8, 8, 1)
	client.fps = 200
	viewer = src

/mob/player/proc/add_filtered(list/look, blend = BLEND_OVERLAY, relay_color, target)
	var/i = ++shown
	var/x = (i - 1) % 5 * 3 + 2
	var/y = round((i - 1) / 5) * 3 + 2
	var/on_plane = 10 + i
	target ||= "*filtered[i]"
	var/atom/movable/screen/plane_master/master = new(null, on_plane, target)
	master.filters = look
	client.screen += master
	// Solid, see-through and added, and at the edge of each other
	var/obj/thing/T = new(locate(x, y, 1), "mid", on_plane)
	T = new(locate(x + 1, y, 1), "uneven", on_plane)
	T.alpha = 90
	T.pixel_x = -9
	T = new(locate(x, y + 1, 1), "slow", on_plane)
	T.alpha = 3
	T = new(locate(x + 1, y + 1, 1), "fast", on_plane)
	T.blend_mode = BLEND_ADD
	T.alpha = 140
	T.pixel_y = -7
	var/atom/movable/screen/relay/relay = new(null, target, i)
	relay.blend_mode = blend
	relay.color = relay_color
	if(copytext(target, 1, 2) == "*")
		client.screen += relay
	return master

/mob/player/proc/add_mask()
	client.screen += new /atom/movable/screen/plane_master(null, 9, "*mask")
	for(var/turf/T in range(7, src))
		if((T.x + T.y) % 3)
			var/obj/thing/O = new(T, "mob", 9)
			O.pixel_x = 11
			O.alpha = T.x % 2 ? 255 : 100

/proc/target(state, x, y, name)
	var/obj/thing/T = new(locate(x, y, 1), state)
	T.render_target = name
	targets += T
	if(copytext(name, 1, 2) == "*")
		var/obj/thing/copy = new(locate(x + 1, y, 1), state)
		copy.icon = null
		copy.render_source = name
		targets += copy
	return T

/mob/verb/act(name as text)
	set hidden = 1
	switch(name)
		if("filters")
			var/mob/player/P = viewer
			P.add_mask()
			var/mask_filter = filter(type = "alpha", render_source = "*mask")
			var/no_color = filter(type = "color", color = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, 0,0,0,0))
			P.add_filtered(filter(type = "bloom", size = 2, offset = 1, threshold = "#000000"))
			P.add_filtered(no_color)
			P.add_filtered(mask_filter)
			P.add_filtered(list(mask_filter, filter(type = "bloom", size = 2, offset = 1), no_color))
			P.add_filtered(filter(type = "drop_shadow", x = 3, y = -3, size = 3, color = "#0030ff90"))
			P.add_filtered(list(filter(type = "blur", size = 2), filter(type = "bloom", size = 2)))
			// /tg/'s emissive mask: white, with the brightness as alpha. The relay makes alpha out of its red
			var/list/red_to_alpha = list(1,0,0,1, 0,1,0,0, 0,0,1,0, 0,0,0,0, 0,0,0,0)
			P.add_filtered(filter(type = "color", color = list(0,0,0,0.33, 0,0,0,0.33, 0,0,0,0.33, 0,0,0,0, 1,1,1,0)),
				relay_color = red_to_alpha)
			P.add_filtered(filter(type = "outline", size = 2, color = "#ff00ffa0"))
			P.add_filtered(filter(type = "alpha", render_source = "*mask", flags = MASK_SWAP), relay_color = red_to_alpha)
			P.add_filtered(filter(type = "color", color = list(0.5,0,0, 0,0.7,0, 0.2,0,0.5)))
			P.add_filtered(list(filter(type = "drop_shadow", x = 5, y = -5, size = 1), filter(type = "outline", size = 1)), BLEND_ADD)
			P.add_filtered(filter(type = "alpha", render_source = "*mask", flags = MASK_INVERSE), BLEND_MULTIPLY)
			P.add_filtered(filter(type = "wave", x = 3, y = 2, size = 2))
			P.add_filtered(filter(type = "drop_shadow", size = 2), target = "named")
			var/atom/movable/screen/plane_master/moving = P.add_filtered(filter(type = "blur", size = 1))
			animate(moving.filters[1], size = 5, time = 20, loop = -1)
			animate(size = 1, time = 20)
		if("tint")
			viewer.client.screen += new /atom/movable/screen/plane_master(null, 60, "*tint")
			var/atom/movable/screen/plane_master/master = viewer.client.screen[length(viewer.client.screen)]
			master.color = list(0.5,0.1,0,0, 0,0.5,0,0, 0,0,0.5,0, 0,0,0,1, 0,0,0,0)
			var/obj/thing/T = new(locate(8, 8, 1), "uneven", 60)
			T.name = "tinted"
			viewer.client.screen += new /atom/movable/screen/relay(null, "*tint", 1)
		if("targets")
			for(var/i in 1 to 6)
				target("mob", 1 + i, 2, "lock[i]")
				target("mob", i * 2, 4, "*part[i]")
			target("mid", 2, 6, "looping")
			target("slow", 4, 6, "*looping")
			var/obj/thing/T = target("mob", 7, 6, "outlined")
			T.filters = filter(type = "outline", size = 2, color = "#00ffff")
			T = target("mob", 9, 6, "*fading")
			animate(T, color = "#2040ff", alpha = 90, time = 15, loop = -1)
			animate(color = "#ffffff", alpha = 255, time = 15)
			// Two in one
			T = target("mob", 11, 6, "*both")
			T = target("uneven", 11, 6, "*both")
			T.alpha = 120
			// A target that shows another
			T = target("mob", 13, 6, "*nested")
			T.icon = null
			T.render_source = "*part1"
			changing = target("mob", 2, 10, "changing")
			changing_too = target("mob", 5, 10, "*changing")
		if("change")
			for(var/obj/thing/T in list(changing, changing_too))
				T.icon_state = "mid"
				sleep(3)
				T.color = "#ff8000"
				sleep(3)
				T.color = list(0,1,0, 1,0,0, 0,0,1)
				sleep(3)
				T.color = null
				T.transform = matrix(45, MATRIX_ROTATE)
				sleep(3)
				T.transform = null
				T.maptext = "<b>text</b>"
				sleep(3)
				T.maptext = null
				flick("once", T)
				sleep(12)
				T.loc = get_step(T, NORTH)
				sleep(3)
				T.overlays += image('icons.dmi', "uneven", pixel_x = 12)
				sleep(3)
				T.overlays.Cut()
				T.filters = filter(type = "drop_shadow", size = 2)
				animate(T.filters[1], size = 6, time = 5)
				sleep(8)
				T.filters = null
				T.alpha = 100
				sleep(3)
	world.log << "RENDERTARGETS did [name]"
