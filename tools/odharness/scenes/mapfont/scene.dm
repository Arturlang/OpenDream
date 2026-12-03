// HUD maptext in a font of the game, as TGMC's action buttons (MAPTEXT_TINY_UNICODE): the font is a resource
// (fonts/<FONT_NAME>.ttf), its family is named in the map's style, and the first maptext in it comes later (a new
// HUD after a body swap). BYOND has the font from the start and draws the text in it from the first frame.
// OD fetched the font when a maptext first used it and drew that maptext in the default face (bigger, wrapped)
// until the font came: TGMC's observer buttons flashed on the first aghost.
// The client case writes go.txt; the scene then puts the button on the screen.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/obj/button
	icon = 'arrow.dmi'
	icon_state = "dot"
	screen_loc = "2,4"
	maptext_width = 96
	maptext_height = 32

/mob
	icon = 'arrow.dmi'
	icon_state = "dot"

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	var/font = FONT_FILE // the font is in the resources
	winset(src, "map", "style=\".tf { font-family: '[FONT_NAME]'; font-size: 14pt; color: white; }\"")
	spawn(5)
		while(client)
			if(fexists("go.txt") && font)
				fdel("go.txt")
				var/obj/button/B = new
				B.maptext = "<span class='tf'>28:51 Wq</span>"
				client.screen += B
				return
			sleep(1)
