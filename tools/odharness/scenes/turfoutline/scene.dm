// TGMC interact designator on a floor (T3): image(loc = turf), appearance = turf.appearance, a 1 px outline,
// override, in client.images. The ring spills 1 px into the four neighbour turfs; which edges stay seen depends on
// the turf draw order. TGMC is SIDE_MAP (-D SIDE). The copy is on the turf at 4,4; the mob at 4,4 is invisible.
// A second copy at 6,2 on a turf of another layer row is not needed: all turfs are on one layer, as TGMC floors.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	icon_size = 32
#ifdef SIDE
	map_format = SIDE_MAP
#endif

/turf
	icon = 'tile.dmi'
	icon_state = "a"

#ifdef TDL
// TGMC floors: LOW_FLOOR_LAYER, TOPDOWN_LAYER + 2 (drawn as in TOPDOWN in a SIDE_MAP)
/turf
	layer = 10002
#endif

/turf/New()
	..()
	icon_state = (x + y) % 2 ? "a" : "b"

/mob
	icon = 'tile.dmi'
	icon_state = "me"
	invisibility = 101

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	var/turf/T = locate(4, 4, 1)
	var/image/I = image(loc = T)
	I.appearance = T.appearance
	I.name = "copy"
	I.filters += filter(type = "outline", size = 1, color = "#ffff00")
	I.override = TRUE
	client.images += I
