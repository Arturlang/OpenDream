// A row for each way to show a mutable appearance with vis_flags, a column for each set of flags.
// The holder is holder.dmi "a", EAST, layer 5, plane 0. The part is part.dmi "b", WEST, layer 3, plane 1, moved half a tile
// to the right. A strip on plane 0 hides the bottom of parts that inherit the holder's plane, and one on plane 1 at layer 4
// hides the top of parts that keep their own layer. golden/client_visflags.json has BYOND's colours and clicks.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = "19x15"
	maxx = 19
	maxy = 15
	maxz = 1
	turf = /turf/floor

/turf/floor
	name = "floor"
	icon = 'part.dmi'
	icon_state = "floor"

/mob
	icon = null
	mouse_opacity = 0

/atom/Click(location, control, params)
	text2file("[name] [params]", "events_[ENGINE].txt")

/obj/holder
	icon = 'holder.dmi'
	icon_state = "a"
	dir = EAST
	layer = 5

/obj/strip
	icon = 'strip.dmi'
	mouse_opacity = 0
	icon_state = "low"
	layer = 10
/obj/strip/high
	icon_state = "high"
	pixel_y = 24
	plane = 1
	layer = 4

// vis_contents doesn't hold refs in BYOND
var/list/kept = list()

/proc/keep(thing)
	kept += thing
	return thing

/proc/part_look(flags)
	// Start from an obj, BYOND doesn't draw atoms with the appearance of a blank new /mutable_appearance
	var/mutable_appearance/MA = new(new /obj)
	MA.icon = 'part.dmi'
	MA.icon_state = "b"
	MA.dir = WEST
	MA.layer = 3
	MA.plane = 1
	MA.pixel_x = 16
	MA.name = "part"
	MA:vis_flags = flags
	return MA

/proc/part_image(flags, loc)
	var/image/I = image(null, loc)
	I.appearance = part_look(flags)
	I.dir = WEST
	return I

/mob/Login()
	..()
	loc = locate(10, 8, 1)
	fdel("events_[ENGINE].txt")
	var/list/sets = list(0, VIS_INHERIT_ICON, VIS_INHERIT_ICON_STATE, VIS_INHERIT_DIR, VIS_INHERIT_LAYER,
		VIS_INHERIT_PLANE, VIS_INHERIT_ID, VIS_INHERIT_LAYER | VIS_UNDERLAY, VIS_HIDE)
	for(var/row in 1 to 7)
		for(var/col in 1 to sets.len)
			var/turf/T = locate(col * 2 - 1, row * 2, 1)
			var/obj/holder/H = new(T)
			H.name = "holder"
			new /obj/strip(get_step(T, EAST))
			new /obj/strip/high(get_step(T, EAST))
			var/flags = sets[col]
			switch(row)
				if(1)
					H.overlays += part_look(flags)
				if(2)
					H.underlays += part_look(flags)
				if(3)
					var/obj/V = new
					V.appearance = part_look(flags)
					H.vis_contents += keep(V)
				if(4)
					H.vis_contents += keep(part_look(flags))
				if(5)
					H.vis_contents += keep(part_image(flags))
				if(6)
					client.images += part_image(flags, H)
				if(7)
					var/obj/V = new
					V.appearance = part_look(0)
					V.vis_flags = flags
					H.overlays += V
	text2file("ready", "events_[ENGINE].txt")
