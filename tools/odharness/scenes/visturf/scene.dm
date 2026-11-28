// TGMC's open space: the turf below goes in the vis_contents of the open turf above. BYOND then draws that turf and
// what is on it at the open turf, each on its own plane. OD did not support turfs in vis_contents: the hole was empty.
// Level 1: a red floor at (3,3) (plane -5) with a green crate on it (plane -4). Level 2: an open turf at (3,3) that
// shows it. The player is at (2,3) on level 2.
/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 2
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/below
	icon = 'tiles.dmi'
	icon_state = "below"
	plane = -5

/turf/hole
	icon = 'tiles.dmi'
	icon_state = "hole"

/turf/hole/New()
	..()
	vis_contents += locate(x, y, z - 1)

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "crate"
	plane = -4

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/player/Login()
	..()
	loc = locate(2, 3, 2)

/world/New()
	..()
	new /turf/below(locate(3, 3, 1))
	new /obj/crate(locate(3, 3, 1))
	new /turf/hole(locate(3, 3, 2))
