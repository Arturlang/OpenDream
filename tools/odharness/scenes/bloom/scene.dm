// filter(type = "bloom"): cells 96 px apart, cell 0 an unfiltered marker. On black, or on grey
// with -D GREY. With -D PLANE the cells have no filters, their plane master has /tg/'s.
/world
	view = "19x15"
	maxx = 19
	maxy = 15
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'cells.dmi'
#ifdef GREY
	icon_state = "floor2"
#else
	icon_state = "floor"
#endif

/mob
	invisibility = 101

/obj/cell
	icon = 'cells.dmi'

// The icon state, then the filter
var/list/cells = list(
	list("grad"),
	list("white"),
	list("white", "threshold" = "#000000", "size" = 2, "offset" = 1),
	list("white", "threshold" = "#000000", "size" = 1, "offset" = 0),
	list("white", "threshold" = "#000000", "size" = 4, "offset" = 0),
	list("white", "threshold" = "#000000", "size" = 4, "offset" = 4),
	list("white", "threshold" = "#000000", "size" = 0, "offset" = 4),
	list("white", "threshold" = "#000000", "size" = 0, "offset" = 0),
	list("white", "bare" = 1),
	list("half", "threshold" = "#000000", "size" = 2, "offset" = 1),
	list("grey", "threshold" = "#000000", "size" = 2, "offset" = 1),
	list("red", "threshold" = "#000000", "size" = 2, "offset" = 1),
	list("orange", "threshold" = "#000000", "size" = 2, "offset" = 1),
	list("orange", "threshold" = "#808080", "size" = 2, "offset" = 1),
	list("white", "threshold" = "#000000", "size" = 2, "offset" = 1, "alpha" = 128),
	list("ramp", "threshold" = "#000000", "size" = 0, "offset" = 0),
	list("ramp", "threshold" = "#808080", "size" = 0, "offset" = 0),
	list("ramp", "threshold" = "#808080", "size" = 2, "offset" = 1),
	list("ramp", "threshold" = "#800000", "size" = 0, "offset" = 0),
	list("grey", "threshold" = "#808080", "size" = 2, "offset" = 1),
	list("half", "threshold" = "#808080", "size" = 2, "offset" = 1),
	list("grey", "threshold" = "#000000", "size" = 0, "offset" = 4),
	list("half", "threshold" = "#000000", "size" = 0, "offset" = 4),
	list("white", "threshold" = "#000000", "size" = 5, "offset" = 3),
	list("white", "threshold" = "#000000", "size" = 0, "offset" = 3),
	list("white", "threshold" = "#000000", "size" = 1, "offset" = 1),
	list("orange", "threshold" = "#000000", "size" = 0, "offset" = 4),
	list("white", "threshold" = "#000000", "size" = 0, "offset" = 1),
	list("white", "threshold" = "#000000", "size" = 0, "offset" = 2),
	list("white", "threshold" = "#000000", "size" = 0.5, "offset" = 0))

/atom/movable/screen/plane_master
	plane = 5
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"

/mob/Login()
	..()
#ifdef PLANE
	var/atom/movable/screen/plane_master/P = new
	P.filters = filter(type = "bloom", threshold = "#000000", size = 2, offset = 1)
	client.screen += P
#endif
	loc = locate(10, 8, 1)
	for(var/i in 0 to cells.len - 1)
		var/obj/cell/C = new(locate(2 + 3 * (i % 6), 13 - 3 * round(i / 6), 1))
		var/list/args_ = cells[i + 1]
		args_ = args_.Copy()
		C.icon_state = args_[1]
		args_.Cut(1, 2)
#ifdef PLANE
		C.plane = 5
		continue
#endif
		if(!args_.len)
			continue
		args_ -= "bare"
		args_["type"] = "bloom"
		C.filters = filter(arglist(args_))
