// MISC-5: the map control's zoom, icon-size, letterbox and zoom-mode. The view is 7x7 tiles (224 px) in a
// 400x300 map. Grey floor with four 1 px white lines a tile; the eye's tile is red. The client case sets the
// values by winset. BYOND shots by_*.png (400x300 window, map only): -D ZOOM1, ZOOM2, ICON16, NOLB, BLUR (zoom 1.5),
// NONE (these before skin.dmf had icon-size = 32); by_dmf.png with icon-size = 32 in skin.dmf, no winset (as zoom=1).

/world
	view = 3
	maxx = 9
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "white"

var/icon/line_icon
var/icon/red_icon

/turf/floor/New()
	..()
	if(!line_icon)
		line_icon = icon('tiles.dmi', "white")
		line_icon.DrawBox("#808080", 1, 1, 32, 32)
		for(var/x in list(4, 13, 22, 29))
			line_icon.DrawBox("#ffffff", x, 1, x, 32)
		red_icon = icon('tiles.dmi', "white")
		red_icon.DrawBox("#ff0000", 1, 1, 32, 32)
	icon = (x == 5 && y == 5) ? red_icon : line_icon

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(5, 5, 1)
#ifdef ZOOM1
	winset(src, "map", "zoom=1")
#endif
#ifdef ZOOM2
	winset(src, "map", "zoom=2")
#endif
#ifdef ICON16
	winset(src, "map", "icon-size=16")
#endif
#ifdef NOLB
	winset(src, "map", "letterbox=false")
#endif
#ifdef BLUR
	winset(src, "map", "zoom=1.5;zoom-mode=blur")
#endif
	world.log << "mapzoom ready"
