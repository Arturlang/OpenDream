// In SIDE_MAP the southern row draws in front, but "the layer var only matters when icons overlap each other in
// the physical space" (BYOND reference). The physical space of a movable is its bounds. TGMC's tram is one
// 2.57 layer subfloor with bounds over the whole tram, and 2.58 layer floor tiles on it: BYOND draws the floor
// tiles over the subfloor. OD sorted the subfloor by its loc row only, so it drew it over all floor tiles to the
// north. OD also did not read bound_* values set at compile time.
// platA gets its bounds at run time (as the tram), platB at compile time. Each has a floor on its north row.
// platC and floorC are on level 1, seen from level 2 through turfs that hold the turfs below in vis_contents
// (TGMC open space). Expected draw order: each plat before its floor.

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 2
	icon_size = 32
	map_format = SIDE_MAP

/turf/hole/New()
	..()
	vis_contents += locate(x, y, z - 1)

/mob
	icon = 'cards.dmi'
	icon_state = "base"
	layer = 4

/obj/plat
	icon = 'cards.dmi'
	icon_state = "body"
	layer = 2.57

/obj/plat/b
	name = "platB"
	bound_width = 96
	bound_height = 96

/obj/top
	icon = 'cards.dmi'
	icon_state = "gloves"
	layer = 2.58

/mob/Login()
	..()
	loc = locate(4, 4, 2)
	var/obj/plat/a = new(locate(1, 1, 2))
	a.name = "platA"
	a.bound_width = 96
	a.bound_height = 96
	new /obj/plat/b(locate(5, 1, 2))
	var/obj/top/t = new(locate(2, 3, 2))
	t.name = "floorA"
	t = new(locate(6, 3, 2))
	t.name = "floorB"
	a = new(locate(1, 5, 1))
	a.name = "platC"
	a.bound_width = 96
	a.bound_height = 96
	t = new(locate(2, 7, 1))
	t.name = "floorC"
	for(var/turf/T in block(1, 5, 2, 3, 7, 2))
		new /turf/hole(T)
