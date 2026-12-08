// client.eye on an obj that holds the mob (TGMC's cryo pod: the mob goes in, reset_perspective() sets the eye to the
// pod). OD attached the client's view to the eye entity and took it as the client's mob: the right-click menu found
// no sight data and listed no verbs at all (playtest T10), "in usr" verbs of held items and the mob's own verbs
// were not offered. BYOND still offers them all.
// The player stands at (6,6); the pod is at (7,6), a crate at (6,7). "Enter Pod" moves the mob into the pod.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 3
	maxx = 11
	maxy = 11
	maxz = 1
	turf = /turf/floor

/turf/floor
	name = "floor"
	icon = 'arrow.dmi'
	icon_state = "floor"

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/obj/crate
	name = "crate"
	icon = 'arrow.dmi'
	icon_state = "arrow"

/obj/crate/verb/kick()
	set name = "Kick"
	set src in view()
	note("kick")

/obj/pod
	name = "pod"
	icon = 'arrow.dmi'
	icon_state = "dot"

/obj/tool
	name = "tool"

/obj/tool/verb/use_tool()
	set name = "Use Tool"
	set src in usr
	note("tool")

/mob
	icon = 'arrow.dmi'
	icon_state = "arrow"

/mob/Login()
	..()
	loc = locate(6, 6, 1)
	new /obj/crate(locate(6, 7, 1))
	new /obj/pod(locate(7, 6, 1))
	new /obj/tool(src)
	note("ready")

/mob/verb/enter_pod()
	set name = "Enter Pod"
	var/obj/pod/P = locate() in world
	loc = P
	client.perspective = EYE_PERSPECTIVE
	client.eye = P
	note("in pod")

/mob/verb/ping_me()
	set name = "Ping Me"
	note("ping")
