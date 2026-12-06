// T46: client.pixel_x/pixel_y move the view (TGMC binoculars and scopes: animate(client, pixel_x = ...)).
// View 3 (7x7). Eye at 10,10 (green). Yellow at 14,10 (one past the east view edge), blue at 10,13 (the north edge).
// A magenta HUD square at screen_loc 1,1. After 0.5 s: animate(client, pixel_x = 64, pixel_y = 32, time = 10).
// -D STATIC sets them at once. -D WALL: an opaque column at x 12 (blue). Clicks on turfs go to clicks_<engine>.txt.
#ifdef OPENDREAM
#define SCENE_ENGINE "od"
#else
#define SCENE_ENGINE "byond"
#endif

/world
#ifdef FAR
	view = 15
	maxx = 60
	maxy = 30
#else
	view = 3
	maxx = 20
	maxy = 20
#endif
	maxz = 1
	turf = /turf/floor
	mob = /mob/viewer
	icon_size = 32

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/floor/Click()
	text2file("click [x],[y] px [usr.client.pixel_x],[usr.client.pixel_y]\n", "clicks_[SCENE_ENGINE].txt")

/obj/hud
	icon = 'tiles.dmi'
	icon_state = "hud"
	screen_loc = "1,1"
	plane = 100

/mob/viewer
	invisibility = 101

/mob/viewer/Login()
	..()
	fdel("clicks_[SCENE_ENGINE].txt")
	loc = locate(10, 10, 1)
	var/turf/T = locate(10, 10, 1)
	T.icon_state = "eye"
	T = locate(14, 10, 1)
	T.icon_state = "far"
	T = locate(10, 13, 1)
	T.icon_state = "north"
	client.screen += new /obj/hud
#ifdef WALL
	for(var/wy in 1 to 20)
		var/turf/W = locate(12, wy, 1)
		W.opacity = 1
		W.icon_state = "north"
#endif
#ifdef FAR
	// As TGMC binoculars: view 15, pixel_x 352. Yellow objs 12 to 26 tiles east of the eye.
	for(var/fx in 22 to 36 step 2)
		var/obj/O = new(locate(fx, 10, 1))
		O.icon = 'tiles.dmi'
		O.icon_state = "far"
	client.pixel_x = 352
	return
#endif
#ifdef STATIC
	client.pixel_x = 64
	client.pixel_y = 32
#else
	spawn(5)
		animate(client, pixel_x = 64, pixel_y = 32, time = 10)
#endif
