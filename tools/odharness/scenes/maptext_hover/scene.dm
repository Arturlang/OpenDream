#ifdef OPENDREAM
#define SCENE_ENGINE "od"
#else
#define SCENE_ENGINE "byond"
#endif

/world
	maxx = 15
	maxy = 15
	maxz = 1
	view = 7
	mob = /mob/viewer

/mob/viewer

/turf
	name = "floor"

// One tile in the middle of the view. The text is one small dot, far from the tile centre.
/obj/screen_button
	name = "button"
	icon = 'button.dmi'
	icon_state = "button"
	screen_loc = "CENTER"
	mouse_opacity = 1
#ifndef NO_MAPTEXT
	maptext = "<span style='font-size:1px'>.</span>"
	maptext_width = 32
	maptext_height = 32
#endif

/obj/screen_button/MouseEntered(location, control, params)
	text2file("entered\n", "hover_[SCENE_ENGINE].txt")
	world.log << "MouseEntered [src]"

/obj/screen_button/Click()
	world.log << "Click [src]"

/client/New()
	. = ..()
	fdel("hover_[SCENE_ENGINE].txt")
	mob.loc = locate(8, 8, 1)
	screen += new /obj/screen_button
