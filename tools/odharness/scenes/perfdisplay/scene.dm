// The client's performance display (MISC-51) over the map's top left corner. A still map: white tiles on the
// left (the display's corner), dark tiles on the right, the mob in the middle. Clicks under the display reach the map.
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
	fps = 20
	turf = /turf/floor

/world/New()
	..()
	for(var/turf/T in block(locate(6, 1, 1), locate(9, 9, 1)))
		T.color = "#202020"

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "white"

/mob
	icon = 'tiles.dmi'
	icon_state = "white"
	color = "#3060ff"

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	client.fps = 60
	note("login")

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/client/Click(atom/object, location, control, params)
	note("Click [object ? "[object.x],[object.y]" : "null"] [control]")
	return ..()
