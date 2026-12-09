// Mouse params icon-x, icon-y, vis-x, vis-y on transformed, offset and big atoms (TG-19). /tg/'s kinesis and scope
// catchers (-D KINESIS) read vis-x: a 480x480 screen object at CENTER-7,CENTER-7 stretched to a 19x15 view.
// Log: events_<engine>.txt, one line per MouseMove: "name params".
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
	icon = 'tiles.dmi'
	icon_state = "floor"
	mouse_opacity = 0

/mob
	icon = null
	mouse_opacity = 0

/atom/MouseMove(location, control, params)
	text2file("[name] [params]", "events_[ENGINE].txt")

/atom/Click(location, control, params)
	text2file("click [name] [params]", "events_[ENGINE].txt")

/obj/screen_t
	icon = 'tiles.dmi'
	layer = 20

/obj/screen_t/New(loc, state, where, matrix/M)
	name = state
	icon_state = state
	screen_loc = where
	if(M)
		transform = M

/obj/screen_t/wide
	icon = 'wide.dmi'

/obj/catcher
	name = "catcher"
	icon = 'catcher.dmi'
	icon_state = "c"
	screen_loc = "CENTER-7,CENTER-7"
	mouse_opacity = 2
	layer = 30

/obj/thing
	icon = 'tiles.dmi'

/obj/thing/New(loc, state)
	..()
	name = state
	icon_state = state

/mob/verb/kinesis()
	var/obj/catcher/C = new
	C.transform = matrix(19 / 15, 0, 0, 0, 1, 0)
	client.screen += C

/mob/Login()
	..()
	loc = locate(20, 15, 1)
	fdel("events_[ENGINE].txt")
#ifdef KINESIS
	kinesis()
#else
	client.screen += new /obj/screen_t(null, "plain", "2,2")
	client.screen += new /obj/screen_t(null, "scaled", "5,2", matrix(2, 0, 0, 0, 2, 0))
	client.screen += new /obj/screen_t(null, "shifted", "9,2", matrix(1, 0, 8, 0, 1, 4))
	client.screen += new /obj/screen_t/wide(null, "turned", "12,2", matrix(0, 1, 0, -1, 0, 0))
	var/obj/screen_t/P = new(null, "pixeled", "16,2")
	P.pixel_x = 6
	P.pixel_y = 3
	client.screen += P
	var/obj/thing/S = new(locate(15, 19, 1), "mapscaled")
	S.transform = matrix(2, 0, 0, 0, 2, 0)
	var/obj/thing/H = new(locate(25, 19, 1), "visholder")
	H.icon = null
	var/obj/thing/V = new(null, "visitem")
	V.pixel_x = 8
	H.vis_contents += V
	var/obj/thing/B = new(locate(20, 19, 1), "big")
	B.icon = 'big.dmi'
	B.pixel_x = -16
#endif
