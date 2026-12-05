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

// Six tiles in a row, each half a tile in from the grid, as TGMC's storage boxes
/obj/screen_boxes
	name = "boxes"
	icon = 'box.dmi'
	icon_state = "button"
	screen_loc = "4:16,2:16 to 9:16,2:16"

/obj/screen_boxes/Click(location, control, params)
	var/list/p = params2list(params)
	text2file("click [p["screen-loc"]]\n", "clicks_[SCENE_ENGINE].txt")

/client/New()
	. = ..()
	fdel("clicks_[SCENE_ENGINE].txt")
	mob.loc = locate(8, 8, 1)
	screen += new /obj/screen_boxes
