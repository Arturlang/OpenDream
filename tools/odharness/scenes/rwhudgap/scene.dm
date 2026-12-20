// RW: a band above and below the map, clicks off. RW's HUD frame is a 640x480 icon at "WEST-5:0,SOUTH:0"
// with a 15x15 view, so the default map grows 5 tiles to the left. The skin is RW's: the map in the left pane of a
// split. Buttons in the panel and the view; turfs named by place. Log: events_<engine>.txt, "click name params".
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = "15x15"
	maxx = 40
	maxy = 30
	maxz = 1
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/floor/New()
	..()
	name = "turf [x],[y]"
	if((x + y) % 2)
		icon_state = "alt"

/mob/player
	name = "player"
	icon = 'tiles.dmi'
	icon_state = "mob"

/atom/Click(location, control, params)
	text2file("click [name] [params]", "events_[ENGINE].txt")

/obj/hudframe
	name = "frame"
	icon = 'hud.dmi'
	icon_state = "frame"
	screen_loc = "WEST-5:0,SOUTH:0"
	layer = 20
	mouse_opacity = 0

/obj/button
	icon = 'tiles.dmi'
	layer = 21

/obj/button/New(loc, id, state, where)
	name = id
	icon_state = state
	screen_loc = where

/mob/player/Login()
	..()
	loc = locate(20, 15, 1)
	fdel("events_[ENGINE].txt")
	client.screen += new /obj/hudframe
	client.screen += new /obj/button(null, "panelbtn", "btn", "WEST-4,SOUTH+2")
	client.screen += new /obj/button(null, "panelcorner", "btn3", "WEST-5,NORTH")
	client.screen += new /obj/button(null, "viewcorner", "btn2", "EAST,NORTH")
	client.screen += new /obj/button(null, "viewbottom", "btn2", "EAST-1,SOUTH")
#ifdef RWFULL
	fullscreen()
#endif

// RW's login: borderless and maximized
/mob/player/verb/fullscreen()
	winset(src, "mainwindow", "is-maximized=false;can-resize=false;titlebar=false;menu=menu")
	winset(src, "mainwindow", "is-maximized=true")
	spawn(20)
		sizes()

/mob/player/verb/windowed()
	winset(src, "mainwindow", "is-maximized=false;can-resize=true;titlebar=true;menu=menu")
	winset(src, "mainwindow", "is-maximized=false")
	spawn(20)
		sizes()

/mob/player/verb/sizes()
	var/w = winget(src, "mainwindow", "size;inner-size;outer-size;is-maximized;titlebar")
	var/m = winget(src, "mapwindow.map", "size;view-size")
	text2file("sizes [w] | [m]", "events_[ENGINE].txt")
