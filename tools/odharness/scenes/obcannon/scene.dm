// TGMC's orbital cannon (code/game/objects/structures/orbital_cannon.dm): a 128x96 icon with bound_width 128,
// bound_height 64, bound_y 64; its loading tray, a 64x64 icon with bound 64x32 and pixel_x -6, pixel_y -9, made at
// x+1,y+1 by the cannon; the tray's warhead and fuel overlays are image("state") with no icon.
// map.dmm: a cannon at 2,2 (as mapped), a warhead at 9,3 and fuel at 10,3 (pixel 3,-4). New(): a cannon at 6,7,
// its tray with a warhead and fuel. The mob is at 6,6, view 5. -D SIDE: SIDE_MAP, as TGMC.
/world
	view = 5
	icon_size = 32
#ifdef SIDE
	map_format = SIDE_MAP
#endif

/turf
	icon = 'tile.dmi'
	icon_state = "a"

/turf/New()
	..()
	icon_state = (x + y) % 2 ? "a" : "b"

/mob
	icon = 'tile.dmi'
	icon_state = "me"
	invisibility = 101

/obj/structure/orbital_cannon
	name = "cannon"
	icon = 'artillery.dmi'
	icon_state = "OBC_unloaded"
	density = TRUE
	layer = 2.9
	appearance_flags = PIXEL_SCALE|LONG_GLIDE
	bound_width = 128
	bound_height = 64
	bound_y = 64
	var/obj/structure/orbital_tray/tray

/obj/structure/orbital_cannon/New()
	..()
	tray = new(locate(x + 1, y + 1, z))

/obj/structure/orbital_tray
	name = "tray"
	icon = 'mainship_64.dmi'
	icon_state = "cannon_tray"
	density = TRUE
	appearance_flags = PIXEL_SCALE|LONG_GLIDE
	layer = 2.91
	bound_width = 64
	bound_height = 32
	pixel_y = -9
	pixel_x = -6

/obj/structure/ob_ammo
	icon = 'mainship.dmi'
	density = TRUE

/obj/structure/ob_ammo/warhead
	name = "warhead"
	icon_state = "ob_warhead_1"

/obj/structure/ob_ammo/ob_fuel
	name = "fuel"
	icon_state = "ob_fuel"
	pixel_x = 3
	pixel_y = -4

/mob/Login()
	..()
	loc = locate(6, 6, 1)
	var/obj/structure/orbital_cannon/C = new(locate(6, 7, 1))
	C.name = "cannon2"
	C.tray.name = "tray2"
	C.tray.overlays += image("cannon_tray_explosive")
	C.tray.overlays += image("cannon_tray_3")
	var/list/L = list()
	for(var/obj/O in world)
		L += "[O.name]@[O.x],[O.y] locs=[length(O.locs)]"
	world.log << "objs [jointext(L, " ")]"
