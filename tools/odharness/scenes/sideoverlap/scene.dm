// SIDE_MAP draw order where icons cross into the next row (/tg/: TG-31 items on tables, TG-35 firelocks on 2-tile doors).
// Tables grey (2.8), items red (3, pixel_y) or orange (3, pixel_z), firelocks green (2.6), doors blue (2.7).
// Columns 1-5 rows 2-3: tables; item at 1,3 py -16; at 2,3 pz -16; at 3,2 py +16; at 4,3 px +16 py -16 (4 tables).
// 7,2: 32x64 door, bound_height 64; 9,2: the same icon, no bounds. Firelocks on both rows of each.
// 1,6: 64x32 door, bound_width 64, firelocks on 1,6 and 2,6.
// BYOND 516 (byond.png): pixel_y is a place in the row sort, pixel_z is not; where places overlap, layer decides.
// 9,6: a wall mount (4.25, py 32) is in the row north of a mob (4, pz 16) on 9,6: the mob is drawn over it.

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	icon_size = 32
	map_format = SIDE_MAP
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = null

/obj/New()
	..()
	name = "[icon_state] [x],[y]"

/obj/table
	icon = 'tiles.dmi'
	icon_state = "table"
	layer = 2.8

/obj/item
	icon = 'tiles.dmi'
	icon_state = "item"
	layer = 3

/obj/fire
	icon = 'tiles.dmi'
	icon_state = "fire"
	layer = 2.6

/obj/door
	icon_state = "door"
	layer = 2.7

/mob/Login()
	..()
	loc = locate(5, 5, 1)

/proc/so_put(type, x, y, px = 0, py = 0, pz = 0)
	var/atom/movable/A = new type(locate(x, y, 1))
	A.pixel_x = px
	A.pixel_y = py
	A.pixel_z = pz
	return A

/world/New()
	..()
	for(var/x in 1 to 5)
		so_put(/obj/table, x, 2)
		so_put(/obj/table, x, 3)
	so_put(/obj/item, 1, 3, 0, -16)
	var/obj/item/I = so_put(/obj/item, 2, 3, 0, 0, -16)
	I.icon_state = "itemz"
	I.name = "itemz 2,3"
	so_put(/obj/item, 3, 2, 0, 16)
	so_put(/obj/item, 4, 3, 16, -16)

	var/obj/door/D = so_put(/obj/door, 7, 2)
	D.icon = 'vdoor.dmi'
	D.bound_height = 64
	D = so_put(/obj/door, 9, 2)
	D.icon = 'vdoor.dmi'
	D = so_put(/obj/door, 1, 6)
	D.icon = 'hdoor.dmi'
	D.bound_width = 64
	// pixel_y is a place: a green (2.6) at 7,6 py 32 sits on row 7, under the table there; at 8,6 py 16 it overlaps it
	so_put(/obj/fire, 7, 6, 0, 32)
	so_put(/obj/table, 7, 7)
	so_put(/obj/fire, 8, 6, 0, 16)
	so_put(/obj/table, 8, 7)
	// A wall mount (red, 4.25) at 9,6 py 32 and a mob (yellow, 4) on 9,6 with pz 16: the mob is in the row in front
	var/obj/item/M = so_put(/obj/item, 9, 6, 0, 32)
	M.layer = 4.25
	M.name = "mount 9,6"
	M = so_put(/obj/item, 9, 6, 0, 0, 16)
	M.icon_state = "mob"
	M.layer = 4
	M.name = "mob 9,6"
	for(var/turf/T in list(locate(7, 2, 1), locate(7, 3, 1), locate(9, 2, 1), locate(9, 3, 1), locate(1, 6, 1), locate(2, 6, 1)))
		new /obj/fire(T)
