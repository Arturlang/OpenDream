#define FLOOR(x, y) ( round((x) / (y)) * (y) )

/world
	maxx = 15
	maxy = 15
	maxz = 1
	view = 7
	mob = /mob/viewer

/mob/viewer

/obj/screen_box
	icon = 'tiles.dmi'
	mouse_opacity = 0

/obj/screen_box/New(loc, state, where)
	icon_state = state
	screen_loc = where

/obj/screen_wide
	icon = 'wide.dmi'
	mouse_opacity = 0

/obj/screen_wide/New(loc, state, where)
	icon_state = state
	screen_loc = where

/client/New()
	. = ..()
	mob.loc = locate(8, 8, 1)
	screen += new /obj/screen_box(null, "marker", "1,1")
	for(var/i in 0 to 4)
		screen += new /obj/screen_box(null, "b[i]", i ? "NORTH,WEST+[i]" : "NORTH,WEST")
	var/switch_width = 4
	for(var/pos_idx in 0 to 11)
		var/x = pos_idx % switch_width
		var/y = FLOOR(pos_idx / switch_width, 1)
		screen += new /obj/screen_box(null, "g[pos_idx]", "NORTH-[(1 + 0.5 + y*1.5)],WEST+[0.5 + x*1.5]")
	for(var/i in 0 to 2)
		screen += new /obj/screen_wide(null, "l[i]", "2:0,[5 - i]:0")
