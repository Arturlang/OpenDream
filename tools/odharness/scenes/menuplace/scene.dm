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
	maxz = 2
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

/turf/hole
	name = "hole"
	icon = null

/mob/Login()
	..()
	loc = locate(10, 8, 1)
	fdel("events_[ENGINE].txt")

	// Objects that are only on the screen, one of them held by the mob
	var/obj/O = thing("button", 1, 1, "full")
	O.loc = null
	O.screen_loc = "2,2"
	client.screen += O
	O = thing("held", 1, 1, "full")
	O.loc = src
	O.screen_loc = "5,2"
	client.screen += O
	O = thing("backdrop", 1, 1, "full", list("layer" = 1))
	O.loc = null
	O.screen_loc = "8,2"
	client.screen += O
	O = thing("heldover", 1, 1, "dot", list("layer" = 5))
	O.loc = src
	O.screen_loc = "8,2"
	client.screen += O
	thing("underheld", 11, 2, "full")
	O = thing("heldabove", 1, 1, "dot", list("layer" = 5))
	O.loc = src
	O.screen_loc = "11,2"
	client.screen += O

	// Another level seen through a hole
	for(var/x in 2 to 4)
		var/turf/lower = locate(x, 5, 2)
		var/turf/hole = new /turf/hole(locate(x, 5, 1))
		lower.vis_flags = VIS_INHERIT_ID // As /tg/ turfs
		hole.vis_contents += lower
	O = thing("below", 3, 5, "half")
	O.z = 2
	thing("overhole", 4, 5, "half")

	// A vis_contents item that is also on the map
	O = thing("holder", 8, 5, "dot")
	var/obj/shown = thing("shown", 17, 5, "half", list("layer" = 2.5))
	O.vis_contents += shown

	// Held by the mob or by an obj on the map, but not visible anywhere
	O = thing("pocket", 11, 5, "half")
	O.loc = src
	O = thing("box", 14, 5, "dot")
	var/obj/inside = thing("inside", 14, 5, "full")
	inside.loc = O

	// Drawn through a render target like /tg/ carbons with an emissive blocker, and groups with a mask
	O = thing("target", 5, 11, "dot", list("appearance_flags" = KEEP_TOGETHER, "render_target" = "drawn1"))
	O.overlays += part("half", list("pixel_x" = 24))
	O = thing("targetturned", 9, 11, "dot", list("appearance_flags" = KEEP_TOGETHER, "render_target" = "drawn2"))
	O.overlays += part("half", list("pixel_x" = 24))
	O.transform = turn(matrix(), 90)
	thing("targetoutline", 12, 11, "half", list("render_target" = "drawn3", "filters" = filter(type = "outline", size = 3, color = "#ffffff")))
	O = thing("maskedgroup", 15, 11, "full", list("appearance_flags" = KEEP_TOGETHER, "filters" = filter(type = "alpha", icon = icon('tiles.dmi', "half"))))
	O.overlays += part("hat")

	text2file("ready", "events_[ENGINE].txt")

// BYOND only lists atoms with a usable verb
/mob/verb/examinate(atom/A as mob|obj|turf in view())
	set name = "Examine"
