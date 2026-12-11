// MISC-56: two objs that look the same, one type with mouse procs. The server dedupes appearances and
// ignored the mouse event flags, so the obj with procs could get the plain obj's appearance: no
// MouseEntered() or MouseDown(). Log: events_<engine>.txt, one line per call.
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

/obj/box
	name = "box"
	icon = 'tiles.dmi'
	icon_state = "box"

/obj/box/hover/MouseEntered(location, control, params)
	note("MouseEntered [x],[y]")

/obj/box/hover/MouseDown(location, control, params)
	note("MouseDown [x],[y]")

var/obj/box/hover/late_box

/world/New()
	..()
	// Plain ones first: their appearances are made first
	new /obj/box(locate(3, 5, 1))
	var/obj/box/faded = new /obj/box(locate(3, 3, 1))
	faded.alpha = 128
	new /obj/box/hover(locate(7, 5, 1))
	late_box = new /obj/box/hover(locate(7, 3, 1))

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	fdel("events_[ENGINE].txt")
	note("ready")

// Run time: the hover box gets the look of the faded plain box
/mob/verb/fade()
	late_box.alpha = 128
	note("faded")

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")
