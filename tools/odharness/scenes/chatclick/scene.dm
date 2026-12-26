// client_chatclick.json has BYOND's results on a grid of points.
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

#define TEXT "<span style='font-size: 20pt; color: white'>MMM</span>"

/proc/speech(atom/target, list/values)
	var/image/I = image(loc = target)
	I.maptext = TEXT
	I.maptext_width = 64
	I.maptext_height = 32
	I.maptext_x = -16
	I.pixel_z = 32
	I.layer = 5
	for(var/key in values)
		I.vars[key] = values[key]
	return I

/obj/proc/label()
	maptext = TEXT
	maptext_width = 64
	maptext_height = 32
	maptext_x = -16
	maptext_y = 32
	layer = 5
	return src

/mob/Login()
	..()
	loc = locate(10, 8, 1)
	fdel("events_[ENGINE].txt")

	var/obj/master/chat = new
	chat.plane = 34
	client.screen += chat

	var/list/chat_look = list("plane" = 34, "appearance_flags" = RESET_COLOR|RESET_TRANSFORM|NO_CLIENT_COLOR|RESET_ALPHA|PIXEL_SCALE|KEEP_APART)
	var/list/group = list("appearance_flags" = KEEP_TOGETHER)
	var/obj/O
	var/image/I

	// A client image with text on an obj
	client.images += speech(thing("image1", 2, 1, "dot"))
	client.images += speech(thing("image0", 5, 1, "dot"), list("mouse_opacity" = 0))
	client.images += speech(thing("image2", 8, 1, "dot"), list("mouse_opacity" = 2))
	client.images += speech(thing("nomouse_image1", 11, 1, "dot", list("mouse_opacity" = 0)))
	client.images += speech(thing("opaque_image1", 14, 1, "dot", list("mouse_opacity" = 2)))
	client.images += speech(thing("opaque_image2", 17, 1, "dot", list("mouse_opacity" = 2)), list("mouse_opacity" = 2))

	client.images += speech(thing("icon_image1", 2, 4, "dot"), list("icon" = 'tiles.dmi', "icon_state" = "half"))
	client.images += speech(thing("icon_image2", 5, 4, "dot"), list("icon" = 'tiles.dmi', "icon_state" = "half", "mouse_opacity" = 2))
	client.images += speech(thing("chat", 8, 4, "full", group), chat_look)
	I = speech(thing("chat2", 11, 4, "full", group), chat_look)
	I.mouse_opacity = 2
	client.images += I
	I = speech(thing("chat_nomaster", 14, 4, "full", group), chat_look)
	I.plane = 35
	client.images += I
	client.images += speech(locate(17, 4, 1))

	// Text of the obj itself
	thing("own1", 2, 7, "dot").label()
	thing("own2", 5, 7, "dot", list("mouse_opacity" = 2)).label()
	thing("own0", 8, 7, "dot", list("mouse_opacity" = 0)).label()
	thing("noicon1", 11, 7, null).label()
	thing("noicon2", 14, 7, null, list("mouse_opacity" = 2)).label()
	thing("own_group", 17, 7, "dot", group).label()

	// Text of an overlay
	O = thing("overlay1", 2, 10, "dot")
	O.overlays += speech(null)
	O = thing("overlay_opaque", 5, 10, "dot", list("mouse_opacity" = 2))
	O.overlays += speech(null)
	O = thing("overlay_group", 8, 10, "dot", group)
	O.overlays += speech(null)
	thing("noicon_opaque", 11, 10, null, list("mouse_opacity" = 2))
	O = thing("own_turned", 14, 10, "dot").label()
	O.transform = turn(matrix(), 90)

	// On the screen
	O = thing("screen1", 1, 1, "dot").label()
	O.loc = null
	O.screen_loc = "2,13"
	client.screen += O
	O = thing("screen2", 1, 1, "dot", list("mouse_opacity" = 2)).label()
	O.loc = null
	O.screen_loc = "5,13"
	client.screen += O
	O = thing("screen_noicon", 1, 1, null).label()
	O.loc = null
	O.screen_loc = "8,13"
	client.screen += O
	O = thing("screen_noicon2", 1, 1, null, list("mouse_opacity" = 2)).label()
	O.loc = null
	O.screen_loc = "11,13"
	client.screen += O
	text2file("ready", "events_[ENGINE].txt")

// BYOND only lists atoms with a usable verb
/mob/verb/examinate(atom/A as mob|obj|turf in view())
	set name = "Examine"
