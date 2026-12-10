// SHUTTLE-8 (OD only): level 2 is a small ship (turfs 2,2 to 5,4), a /datum/od_grid over level 1's green floor.
// Its four hull corners are diagonal walls (half of the tile clear, as /tg/'s titanium corners in flight). SW, SE and
// NW have no underlay: the host floor must show in their clear half. NE has an underlay of ship floor (as a /tg/
// corner whose open side faces inside the ship): ship floor shows there, not the host.
// Walls are on plane 1, floors on plane 0 (as /tg/'s wall and floor planes).
// Verbs: pose cx cy a (ship centre on level 1, degrees counterclockwise), board (player to 3,3 on the ship).
/world
	view = 6
	maxx = 24
	maxy = 24
	maxz = 2
	fps = 10
	turf = /turf/hostfloor
	mob = /mob/player

/turf/hostfloor
	icon = 'tiles.dmi'
	icon_state = "hostfloor"

/turf/space
	icon = 'tiles.dmi'
	icon_state = "space"

/turf/ship
	icon = 'tiles.dmi'
	icon_state = "shipfloor"

/turf/ship/wall
	icon_state = "wall"
	plane = 1

/turf/ship/wall/sw
	icon_state = "diag_sw"

/turf/ship/wall/se
	icon_state = "diag_se"

/turf/ship/wall/nw
	icon_state = "diag_nw"

/turf/ship/wall/ne
	icon_state = "diag_ne"

/turf/ship/wall/ne/New()
	..()
	var/image/under = image('tiles.dmi', icon_state = "shipfloor")
	under.plane = 0
	underlays += under

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"
	layer = 5
	plane = 2

var/datum/od_grid/ship

/mob/player/Login()
	..()
	loc = locate(12, 3, 1)

/mob/verb/pose(cx as num, cy as num, a as num)
	ship.place(cx, cy, a)
	world.log << "pose [world.time] [cx] [cy] [a]"

/mob/verb/board()
	loc = locate(3, 3, 2)

/mob/verb/leave()
	loc = locate(12, 3, 1)

/world/New()
	..()
	for(var/turf/T in block(locate(1, 1, 2), locate(world.maxx, world.maxy, 2)))
		new /turf/space(T)
	__od_level_bounds(2, 2, 2, 5, 4)
	for(var/turf/T in block(locate(2, 2, 2), locate(5, 4, 2)))
		new /turf/ship/wall(T)
	for(var/turf/T in block(locate(3, 3, 2), locate(4, 3, 2)))
		new /turf/ship(T)
	new /turf/ship/wall/sw(locate(2, 2, 2))
	new /turf/ship/wall/se(locate(5, 2, 2))
	new /turf/ship/wall/nw(locate(2, 4, 2))
	new /turf/ship/wall/ne(locate(5, 4, 2))
	ship = new /datum/od_grid(2, 1)
	ship.place(12, 6.5, 0)
