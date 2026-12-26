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

// A body built like in /tg/, with an empty icon and body parts and clothes as overlays
/proc/body(name, x, y, list/values)
	var/obj/O = thing(name, x, y, "clear", values)
	O.overlays += part("legs", list("layer" = -30))
	O.overlays += part("torso", list("layer" = -29))
	O.overlays += part("head", list("layer" = -28))
	var/image/vest = part("vest", list("layer" = -10))
	vest.overlays += part("dot", list("pixel_x" = -12, "appearance_flags" = KEEP_APART))
	O.overlays += vest
	O.overlays += part("hat", list("layer" = -5, "pixel_z" = 28))
	return O

/mob/Login()
	..()
	loc = locate(10, 8, 1)
	fdel("events_[ENGINE].txt")

	var/obj/master/hidden = new
	hidden.plane = 5
	hidden.mouse_opacity = 0
	client.screen += hidden

	var/obj/O
	// Row 2
	thing("plain", 2, 2, "half")
	thing("opaque", 5, 2, "half", list("mouse_opacity" = 2))
	thing("nomouse", 8, 2, "half", list("mouse_opacity" = 0))
	O = thing("faroverlay", 11, 2, "dot")
	O.overlays += part("half", list("pixel_x" = 32))
	O = thing("nomouseoverlay", 14, 2, "dot")
	O.overlays += part("half", list("pixel_x" = 32, "mouse_opacity" = 0))
	O = thing("nomouseholder", 17, 2, "dot", list("mouse_opacity" = 0))
	O.overlays += part("half", list("pixel_x" = 32, "mouse_opacity" = 1))

	// Row 5
	thing("shifted", 2, 5, "full", list("pixel_x" = 24, "pixel_y" = -24))
	thing("lifted", 5, 5, "full", list("pixel_z" = 24, "pixel_w" = 24))
	thing("turned", 8, 5, "half", list("transform" = turn(matrix(), 90)))
	thing("scaled", 11, 5, "dot", list("transform" = matrix(3, 0, 0, 0, 3, 0)))
	thing("corner", 14, 4, "corner", list("icon" = 'big.dmi'))
	thing("ring", 17, 6, "ring", list("icon" = 'big.dmi', "pixel_x" = -32, "pixel_y" = -32, "layer" = 2.5))

	// Row 8
	body("body", 2, 8, list("appearance_flags" = KEEP_TOGETHER))
	body("loosebody", 5, 8)
	O = body("lyingbody", 8, 8, list("appearance_flags" = KEEP_TOGETHER))
	O.transform = turn(matrix(), 90)
	O = body("bigbody", 11, 8, list("appearance_flags" = KEEP_TOGETHER))
	O.transform = matrix(1.5, 0, 0, 0, 1.5, 8)
	O = body("lowbody", 14, 8, list("appearance_flags" = KEEP_TOGETHER))
	O.filters = filter(type = "displace", icon = icon('tiles.dmi', "down"), size = 8, x = 0, y = 0)
	O = body("outlined", 17, 8, list("appearance_flags" = KEEP_TOGETHER))
	O.filters = filter(type = "outline", size = 3, color = "#ffffff")

	// Row 11
	O = thing("holder", 2, 11, "dot")
	var/obj/V = thing("visitem", 2, 11, "half", list("pixel_x" = 32))
	V.loc = null
	O.vis_contents += V
	O = thing("idholder", 5, 11, "dot")
	V = thing("iditem", 5, 11, "half", list("pixel_x" = 32, "vis_flags" = VIS_INHERIT_ID))
	V.loc = null
	O.vis_contents += V
	O = thing("imaged", 8, 11, "dot")
	var/image/I = image('tiles.dmi', O, "half")
	I.pixel_x = 32
	client.images += I
	O = thing("replaced", 11, 11, "full")
	I = image('tiles.dmi', O, "dot")
	I.override = TRUE
	client.images += I
	I = image('tiles.dmi', locate(14, 11, 1), "half")
	I.name = "turfimage"
	I.layer = 5
	client.images += I
	O = thing("hiddenplane", 17, 11, "full", list("plane" = 5))

	// Row 14
	thing("under", 2, 14, "full", list("layer" = 3))
	thing("over", 2, 14, "full", list("layer" = 4))
	thing("unseen", 5, 14, "full", list("alpha" = 0))
	thing("faint", 8, 14, "full", list("alpha" = 1))
	thing("invisible", 11, 14, "full", list("invisibility" = 50))
	thing("clear", 14, 14, "clear")
	thing("noicon", 17, 14, null)
	text2file("ready", "events_[ENGINE].txt")

// BYOND only lists atoms with a usable verb
/mob/verb/examinate(atom/A as mob|obj|turf in view())
	set name = "Examine"
