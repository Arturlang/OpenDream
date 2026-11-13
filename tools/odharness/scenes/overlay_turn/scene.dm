/world
	maxx = 15
	maxy = 15
	maxz = 1
	view = 7
	mob = /mob/viewer

/mob/viewer

/turf
	icon = 'dirs.dmi'
	icon_state = "none"

/obj/parent
	dir = EAST

/obj/parent/together
	appearance_flags = KEEP_TOGETHER

/obj/parent/New(loc, how)
	..()
	var/mutable_appearance/M = new
	M.icon = 'dirs.dmi'
	M.icon_state = "d"
	switch(how)
		if("set_south")
			M.dir = SOUTH
		if("set_west")
			M.dir = WEST
		if("set_east")
			M.dir = EAST
		if("image_west")
			M = image('dirs.dmi', icon_state = "d", dir = WEST)
		if("blocker")
			dir = SOUTH
			M.dir = dir
	overlays += M
	dir = EAST

/client/New()
	. = ..()
	mob.loc = locate(8, 8, 1)
	var/list/parents = list()
	var/x = 2
	for(var/how in list("default", "set_south", "set_west", "set_east", "image_west", "blocker"))
		parents += new /obj/parent(locate(x, 8, 1), how)
		parents += new /obj/parent/together(locate(x, 6, 1), how)
		x++
#ifdef TURN_LATER
	// Turn while the client watches: green (NORTH) unless the overlay keeps its own dir
	spawn(30)
		for(var/obj/parent/P in parents)
			P.dir = NORTH
#endif
