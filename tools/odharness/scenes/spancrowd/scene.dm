// TG-40: SIDE_MAP with many sprites whose place is not one whole row (items at pixel_y -6, as /tg/'s dropped
// items) that break no place rule, and big 96x96 icons over them. Turfs are on their own plane (as /tg/'s floor plane).
// Items (3) on even rows, mobs (4) on odd rows, big icons (4.5) on rows 3, 7, 11: every overlapping pair is in row order.
#define FLOOR_PLANE -6

/world
	view = 7
	maxx = 15
	maxy = 15
	maxz = 1
	icon_size = 32
	map_format = SIDE_MAP
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = FLOOR_PLANE

/mob
	icon = null

/mob/Login()
	..()
	loc = locate(8, 7, 1) // an odd row: no item under the player

/obj/item
	icon = 'tiles.dmi'
	icon_state = "item"
	layer = 3
	pixel_y = -6

/obj/walker
	icon = 'tiles.dmi'
	icon_state = "mob"
	layer = 4

/obj/big
	icon = 'big.dmi'
	icon_state = "big"
	layer = 4.5

/world/New()
	..()
	for(var/y in 2 to 14 step 2)
		for(var/x in 1 to 15)
			new /obj/item(locate(x, y, 1))
	for(var/y in 1 to 15 step 2)
		for(var/x in 1 to 15 step 3)
			new /obj/walker(locate(x, y, 1))
	for(var/y in list(3, 7, 11))
		for(var/x in list(2, 8, 13))
			new /obj/big(locate(x, y, 1))

// PERF-16: the eye walks 3 tiles east and back (n = 1) or stands (n = 0): frames with a moving view
/mob/var/pacing = 0
/mob/verb/eyewalk(n as num)
	pacing = n
	density = 0
	spawn()
		var/d = EAST
		var/k = 0
		while(pacing)
			step(src, d)
			if(++k == 3)
				k = 0
				d = turn(d, 180)
			sleep(2)

/mob/verb/cfps(n as num)
	usr.client.fps = n
