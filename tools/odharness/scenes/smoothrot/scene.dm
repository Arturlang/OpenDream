// MISC-50 (OD only): turned sprites for the smooth rotations option (opendream.smooth_rotate).
// View 9x7 tiles (288x224 px) in an 864x672 window: 3 screen pixels for each map pixel.
// Eye at 12,12. A 16x16 white square (icon "sq") on a black floor, turned 0, 17, 30 and 45 degrees:
//   row y=14: PIXEL_SCALE, x = 9, 11, 13, 15
//   row y=12: no PIXEL_SCALE, same x
//   row y=10: x=9 outline filter (size 2, green), x=12 scaled 2 and turned 30 with PIXEL_SCALE, x=15 blur (size 1)
// A ship (level 2, 3x2 white tiles) flies over level 1 at 12,4 turned 30 degrees. Verbs: toship, tosprites,
// cfps N (client.fps), spin (the ship turns for 18 s), board (grey tiles on the host, player on the ship).
/world
	view = "9x7"
	maxx = 24
	maxy = 24
	maxz = 2
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/ship
	icon = 'tiles.dmi'
	icon_state = "ship"

/mob/player
	icon = null

/mob/player/Login()
	..()
	loc = locate(12, 12, 1)
	client.fps = 60
	client.screen += new /obj/stretched

// A screen object stretched as /tg/'s nightvision overlay (PIXEL_SCALE, 1.27 wide), black on the black floor: not
// turned, so it must not keep the map at scale (MISC-54)
/obj/stretched
	icon = 'tiles.dmi'
	icon_state = "floor"
	screen_loc = "1,1"
	appearance_flags = PIXEL_SCALE
	transform = matrix(1.27, 0, 0, 0, 1, 0)

/mob/verb/toship()
	loc = locate(12, 4, 1)

/mob/verb/tosprites()
	loc = locate(12, 12, 1)

// Nothing turned in view (MISC-54: the option draws as off there)
/mob/verb/toplain()
	loc = locate(12, 20, 1)

// On board: the host turns. Each host tile gets a grey obj that fills it (as /tg/'s lighting tiles): with a fade
// on their sides the black floor showed in lines between them.
/mob/verb/board()
	for(var/turf/T in block(locate(1, 1, 1), locate(world.maxx, 9, 1)))
		new /obj/greytile(T)
	loc = locate(3, 3, 2)

/obj/greytile
	icon = 'tiles.dmi'
	icon_state = "grey"

/mob/verb/cfps(n as num)
	usr.client.fps = n

// A ship that turns all the time (frame time with the option on and off)
/mob/verb/spin()
	spawn(0)
		for(var/a in 0 to 360)
			ship.place(12, 4, a)
			sleep(world.tick_lag)

/obj/sq
	icon = 'tiles.dmi'
	icon_state = "sq"

/obj/sq/New(loc, angle, pixel_scale)
	..()
	var/matrix/M = matrix()
	M.Turn(angle)
	transform = M
	if(pixel_scale)
		appearance_flags |= PIXEL_SCALE
	name = "sq[angle][pixel_scale ? "p" : ""]"

var/datum/od_grid/ship

/world/New()
	..()
	var/list/angles = list(0, 17, 30, 45)
	for(var/i in 1 to 4)
		new /obj/sq(locate(7 + 2 * i, 14, 1), angles[i], TRUE)
		new /obj/sq(locate(7 + 2 * i, 12, 1), angles[i], FALSE)
	var/obj/sq/O = new(locate(9, 10, 1), 0, FALSE)
	O.filters = filter(type = "outline", size = 2, color = "#00ff00")
	O = new(locate(12, 10, 1), 0, TRUE)
	var/matrix/M = matrix()
	M.Scale(2)
	M.Turn(30)
	O.transform = M
	O = new(locate(15, 10, 1), 0, FALSE)
	O.filters = filter(type = "blur", size = 1)
	__od_level_bounds(2, 2, 2, 4, 3)
	for(var/turf/T in block(locate(2, 2, 2), locate(4, 3, 2)))
		new /turf/ship(T)
	ship = new /datum/od_grid(2, 1)
	ship.place(12, 4, 30)
