// Shuttle grids, stage 2 (OD only): level 2 is a small ship (turfs 2,2 to 6,5), a /datum/od_grid over level 1, at
// a place and angle set from DM. Marks: marka (2,2), markb (6,2), markc (2,5); a crate at (4,3); an opaque wall at
// (5,4). Host marks on level 1: hostmark (10,12), hostmark2 (15,13); a host obj hostbox at (8,9).
// Verbs (the test runs them as commands): pose cx cy a (ship centre on level 1, angle in degrees, counterclockwise),
// fly (a set path, one step a tick), board (player to 3,4 on the ship), leave (player to 12,3 on level 1).
// The ship's grid point (x, y) is the centre of its turf (x, y). Each pose goes to world.log: "pose T cx cy a".
/world
	view = 8
	maxx = 24
	maxy = 24
	maxz = 2
	fps = 10
	turf = /turf/space
	mob = /mob/player

/turf/space
	icon = 'tiles.dmi'
	icon_state = "space"

/turf/hostmark
	icon = 'tiles.dmi'
	icon_state = "hostmark"

/turf/hostmark2
	icon = 'tiles.dmi'
	icon_state = "hostmark2"

/turf/ship
	icon = 'tiles.dmi'
	icon_state = "shipfloor"

/turf/ship/a
	icon_state = "marka"

/turf/ship/b
	icon_state = "markb"

/turf/ship/c
	icon_state = "markc"

/turf/ship/wall
	icon_state = "wall"
	opacity = 1

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "crate"

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"
	layer = 5

// SHUTTLE-6: a host obj for the mouse across the hull. Each mouse proc goes to world.log: "mouse <what> ...".
/obj/hostbox
	icon = 'tiles.dmi'
	icon_state = "hostmark2"
	color = "#808080"

/atom/MouseEntered(location, control, params)
	world.log << "mouse enter [name] [x],[y],[z] [params]"

/atom/MouseExited(location, control, params)
	world.log << "mouse exit [name] [x],[y],[z]"

/atom/Click(location, control, params)
	world.log << "mouse click [name] [x],[y],[z] dist [get_dist(usr, src)] dir [get_dir(usr, src)] back [get_dist(src, usr)] [get_dir(src, usr)] [params]"

/atom/MouseDrop(over_object, src_location, over_location, src_control, over_control, params)
	world.log << "mouse drop [name] onto [over_object] [params]"

var/ship_cx = 12
var/ship_cy = 7.5
var/ship_a = 0
var/ship_flying = 0
var/ship_step = 0

var/datum/od_grid/ship

// The SS14 hull rules (set before the grid takes its level): the breach (od_ship_block 0) is a hole
/datum/od_grid/ss14
	ss14 = 1

/proc/ship_place(cx, cy, a)
	ship_cx = cx
	ship_cy = cy
	ship_a = a
	// The datum's pivot is the centre of the ship's turfs, (4, 3.5). The datum keeps it on level 1's turfs: a test
	// that puts the ship far off the level (out of PVS range) uses the test proc.
	if(cx > world.maxx + 50)
		__od_level_place(2, 1, cx, cy, a)
	else
		ship.place(cx, cy, a)
	world.log << "pose [world.time] [cx] [cy] [a]"

/proc/ship_fly()
	while(ship_flying)
		ship_step++
		ship_place(12 + 1 * cos(ship_step * 3), 7.5 + 1 * sin(ship_step * 3), ship_step * 3)
		sleep(world.tick_lag)

/mob/player/Login()
	..()
	client.fps = 60 // Map frames between server ticks (client.fps 0 draws at world.fps, as BYOND)
	loc = locate(12, 3, 1)

// The right-click menu only lists atoms with a verb
/mob/verb/look_at(atom/A in view())

/mob/verb/pose(cx as num, cy as num, a as num)
	ship_flying = 0
	ship_place(cx, cy, a)

/mob/verb/fly()
	if(ship_flying)
		return
	ship_flying = 1
	spawn(0)
		ship_fly()

/mob/verb/board()
	loc = locate(3, 4, 2)

/mob/verb/leave()
	loc = locate(12, 3, 1)

// A ship floor destroyed (now world.turf) and built again
/mob/verb/hole(x as num, y as num)
	new /turf/space(locate(x, y, 2))

// A game's own space type (tg /turf/open/space): not world.turf, but od_ship_block 0, so a hole too
/turf/breach
	icon = 'tiles.dmi'
	icon_state = "space"
	od_ship_block = 0

/mob/verb/breach(x as num, y as num)
	new /turf/breach(locate(x, y, 2))

/mob/verb/fill(x as num, y as num)
	new /turf/ship(locate(x, y, 2))

/mob/verb/hostmark(x as num, y as num)
	new /turf/hostmark(locate(x, y, 1))

/mob/verb/edge() // The west hull tile next to markc
	loc = locate(2, 4, 2)

/world/New()
	..()
	new /turf/hostmark(locate(10, 12, 1))
	new /turf/hostmark2(locate(15, 13, 1))
	new /obj/hostbox(locate(8, 9, 1))
	__od_level_bounds(2, 2, 2, 6, 5)
	for(var/turf/T in block(locate(2, 2, 2), locate(6, 5, 2)))
		new /turf/ship(T)
	new /turf/ship/a(locate(2, 2, 2))
	new /turf/ship/b(locate(6, 2, 2))
	new /turf/ship/c(locate(2, 5, 2))
	new /turf/ship/wall(locate(5, 4, 2))
	new /obj/crate(locate(4, 3, 2))
	ship = new /datum/od_grid/ss14(2, 1)
	ship_place(12, 7.5, 0)
