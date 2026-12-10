// A screen object with KEEP_TOGETHER, an overlay and mouse_opacity 2, as /tg/ shows a C-20r in a backpack (TG-33).
// Log: events_<engine>.txt, one line per Click(): "name params".
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = "19x15"
	maxx = 40
	maxy = 30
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

/obj/gun
	name = "gun"
	icon = 'tiles.dmi'
	icon_state = "gun"
	appearance_flags = KEEP_TOGETHER
	mouse_opacity = 2
	screen_loc = "4:16,2:16"
	layer = 20

/obj/gun/New()
	..()
	var/image/I = image('tiles.dmi', "mag")
	I.transform = matrix(0.5, 0, 0, 0, 0.5, 0)
	overlays += I

/mob/Login()
	..()
	loc = locate(20, 15, 1)
	fdel("events_[ENGINE].txt")
	client.screen += new /obj/gun
