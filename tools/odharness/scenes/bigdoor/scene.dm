// TGMC multi-tile airlocks: a 64x32 (or 32x64) icon with bound_width (or bound_height) 64 set from dir in New(),
// on the bottom left turf. The sprite covers both tiles, and a click on the second tile hits the door.
// No maxz: BYOND makes level 1 anyway (OD made no level, so the mob was in nullspace and the view black).
// Doors: "hdoor" at 2,5 (covers 2,5 and 3,5), "vdoor" at 6,2 (covers 6,2 and 6,3). The mob is at 4,4.

/world
	view = 3
	maxx = 7
	maxy = 7
	icon_size = 32

/turf
	icon = 'tile.dmi'
	icon_state = "floor"

/mob
	icon = 'tile.dmi'
	icon_state = "me"

/obj/door
	density = 1
	opacity = 1
	dir = EAST
	layer = 3

/obj/door/New(loc, d)
	..()
	if(d)
		dir = d
	if(dir in list(EAST, WEST))
		bound_width = 64
	else
		bound_height = 64

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	var/obj/door/h = new(locate(2, 5, 1))
	h.name = "hdoor"
	h.icon = 'door.dmi'
	h.icon_state = "door"
	var/obj/door/v = new(locate(6, 2, 1), NORTH)
	v.name = "vdoor"
	v.icon = 'vdoor.dmi'
	v.icon_state = "door"
	// The second turfs list the doors, as in BYOND
	world.log << "contents 3,5: [json_encode(bigdoor_names(locate(3, 5, 1)))] 6,3: [json_encode(bigdoor_names(locate(6, 3, 1)))]"

/proc/bigdoor_names(turf/T)
	var/list/L = list()
	for(var/atom/movable/M in T)
		L += M.name
	return L

/atom/Click(location, control, params)
	world.log << "Click [name]"
