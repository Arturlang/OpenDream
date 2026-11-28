// TGMC multi-z: a closed maintenance hatch on the level below an open space hid all tiles behind the hole after
// the player went up. OD found the entities for sight on the viewport's map, which for a frame after a z change
// is still the old level, and kept that sight until something changed it.
// Level 1: an opaque door at (3,3), under a hole at (3,3) on level 2. The player starts at (2,3) on level 1 and
// goes up to (2,3) on level 2 after a second. The tiles east of the hole must be in sight.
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

/turf/hole
	icon = 'tiles.dmi'
	icon_state = "hole"

/turf/hole/New()
	..()
	vis_contents += locate(x, y, z - 1)

/obj/door
	icon = 'tiles.dmi'
	icon_state = "crate"
	opacity = 1

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/player/Login()
	..()
	loc = locate(2, 3, 1)
	spawn(10)
		loc = locate(2, 3, 2)

/world/New()
	..()
	new /obj/door(locate(3, 3, 1))
	new /turf/hole(locate(3, 3, 2))
