// TGMC guns fire from client/MouseDown() until client/MouseUp() and aim with client/MouseDrag(); each needs
// control == "mapwindow.map" (here "mainwindow.map"). OD called none of them and gave Click() no control.
// Log: events_<engine>.txt, one line per call.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "white"

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	fdel("events_[ENGINE].txt")
	note("ready")

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/where(atom/A)
	return A ? "[A.x],[A.y]" : "null"

/client/MouseDown(atom/object, location, control, params)
	note("MouseDown object=[where(object)] loc=[where(location)] control=[control] left=[!!params2list(params)["left"]]")
	return ..()

/client/MouseUp(atom/object, location, control, params)
	note("MouseUp object=[where(object)] control=[control]")
	return ..()

/client/MouseDrag(atom/src_object, over_object, src_location, over_location, src_control, over_control, params)
	note("MouseDrag src=[where(src_object)] over=[where(over_object)] src_control=[src_control] over_control=[over_control] left=[!!params2list(params)["left"]]")
	return ..()

/client/MouseDrop(atom/src_object, over_object, src_location, over_location, src_control, over_control, params)
	note("MouseDrop src=[where(src_object)] over=[where(over_object)]")
	return ..()

/client/Click(atom/object, location, control, params)
	note("Click object=[where(object)] loc=[where(location)] control=[control]")
	return ..()
