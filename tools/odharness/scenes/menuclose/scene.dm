// Clicks while the right-click menu is open. The player stands at (4,4), a crate at (5,4), a barrel at (3,4).
// The map is 6 tiles wide and the view 7, so the column east of x=6 has no turf: a right click there lists nothing.
// Log: events_<engine>.txt, one line for each Click() and each verb that runs.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 3
	maxx = 6
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	name = "floor"
	icon = 'arrow.dmi'
	icon_state = "floor"

/obj/crate
	name = "crate"
	icon = 'arrow.dmi'
	icon_state = "arrow"

/obj/barrel
	name = "barrel"
	icon = 'arrow.dmi'
	icon_state = "dot"

/mob
	icon = 'arrow.dmi'
	icon_state = "arrow"

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/where(atom/A)
	return A ? "[A.x],[A.y]" : "null"

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	fdel("events_[ENGINE].txt")
	new /obj/crate(locate(5, 4, 1))
	new /obj/barrel(locate(3, 4, 1))
	verbs += /mob/proc/poke
	note("ready")

/mob/proc/poke(atom/A as obj|mob|turf in view())
	set name = "Poke"
	note("call=Poke [A.name]")

/client/Click(atom/object, location, control, params)
	note("Click object=[where(object)]")
	return ..()
