// One atom per tile, three tiles apart. golden/client_<scene>.json has BYOND's clicks and right-click menus on a grid of points.
// Each Click() is logged to events_<engine>.txt as "name params".
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = "19x15"
	maxx = 19
	maxy = 15
	maxz = 1
	turf = /turf/floor

/turf/floor
	name = "floor"
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = null
	mouse_opacity = 0

/atom/Click(location, control, params)
	text2file("[name] [params]", "events_[ENGINE].txt")

/obj
	icon = 'tiles.dmi'

/obj/master
	name = ""
	screen_loc = "1,1"
	appearance_flags = PLANE_MASTER

/proc/thing(name, x, y, state, list/values)
	var/obj/O = new(locate(x, y, 1))
	O.name = name
	O.icon_state = state
	if(!state)
		O.icon = null
	for(var/key in values)
		O.vars[key] = values[key]
	return O

/proc/part(state, list/values, icon = 'tiles.dmi')
	var/image/I = image(icon, state)
	for(var/key in values)
		I.vars[key] = values[key]
	return I

/mob/Login()
	..()
	loc = locate(10, 8, 1)
	fdel("events_[ENGINE].txt")

	var/list/group = list("appearance_flags" = KEEP_TOGETHER)
	var/obj/O
	// A group with a member next to it
	O = thing("right", 2, 2, "dot", group)
	O.overlays += part("half", list("pixel_x" = 24))
	O = thing("left", 6, 2, "dot", group)
	O.overlays += part("half", list("pixel_x" = -24))
	O = thing("above", 9, 2, "dot", group)
	O.overlays += part("half", list("pixel_y" = 24))
	O = thing("below", 12, 3, "dot", group)
	O.overlays += part("half", list("pixel_y" = -24))
	O = thing("wide", 16, 2, "dot", group)
	O.overlays += part("ring", list("pixel_x" = -32, "pixel_y" = -24), 'big.dmi')

	// Turned, scaled and moved
	O = thing("rightturned", 2, 6, "dot", group)
	O.overlays += part("half", list("pixel_x" = 24))
	O.transform = turn(matrix(), 90)
	O = thing("leftturned", 6, 6, "dot", group)
	O.overlays += part("half", list("pixel_x" = -24))
	O.transform = turn(matrix(), 90)
	O = thing("rightscaled", 9, 6, "dot", group)
	O.overlays += part("half", list("pixel_x" = 24))
	O.transform = matrix(1.5, 0, 0, 0, 1.5, 0)
	O = thing("moved", 13, 6, "dot", group)
	O.overlays += part("half", list("pixel_x" = 24))
	O.transform = matrix(1, 0, 8, 0, 1, 8)
	O = thing("partturned", 17, 6, "dot", group)
	O.overlays += part("half", list("pixel_x" = 24, "transform" = turn(matrix(), 90)))

	// Filters without a group
	thing("outline", 2, 9, "half", list("filters" = filter(type = "outline", size = 4, color = "#ffffff")))
	thing("displaced", 5, 9, "half", list("filters" = filter(type = "displace", icon = icon('tiles.dmi', "full"), size = 12)))
	thing("shadow", 8, 9, "half", list("filters" = filter(type = "drop_shadow", x = 8, y = -8, size = 2, color = "#ffffff")))
	O = thing("outlinepart", 13, 9, "dot")
	O.overlays += part("half", list("pixel_x" = 24, "filters" = filter(type = "outline", size = 4, color = "#ffffff")))
	thing("masked", 17, 9, "full", list("filters" = filter(type = "alpha", icon = icon('tiles.dmi', "half"))))

	// Missing icon state, no icon
	thing("nostate", 2, 12, "nope")
	thing("nostateopaque", 5, 12, "nope", list("mouse_opacity" = 2))
	O = thing("nostatepart", 8, 12, "nope")
	O.overlays += part("half", list("pixel_x" = 24))
	O = thing("noiconpart", 12, 12, null)
	O.overlays += part("half", list("pixel_x" = 24))
	O = thing("noicongroup", 16, 12, null, group)
	O.overlays += part("half", list("pixel_x" = 24))
	O.overlays += part("dot")

	O = thing("opaquegroup", 2, 14, "dot", group)
	O.mouse_opacity = 2
	O.overlays += part("half", list("pixel_x" = 24))
	O = thing("nested", 7, 14, "dot", group)
	var/image/inner = part("dot", list("appearance_flags" = KEEP_TOGETHER, "pixel_x" = 16))
	inner.overlays += part("half", list("pixel_x" = 24))
	O.overlays += inner
	O = thing("noiconbody", 11, 14, null, group)
	O.overlays += part("half")
	O = thing("apart", 16, 14, "dot", group)
	O.overlays += part("half", list("pixel_x" = 24, "appearance_flags" = KEEP_APART))
	text2file("ready", "events_[ENGINE].txt")

// BYOND only lists atoms with a usable verb
/mob/verb/examinate(atom/A as mob|obj|turf in view())
	set name = "Examine"
