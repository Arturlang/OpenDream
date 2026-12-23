// OD only. A white 9x9 ship over a blue host, any other color is a seam between tiles.
// -D BIG makes the ship 31x31, -D NOTCH leaves out its northeast part. Verbs:
//  pose(angle, dx, dy): turns the ship and moves it dx, dy from the middle
//  spin(from, step, dx, dy): turns the ship by step degrees and shifts it by dx, dy every tick, a step of 0 stops it
//  seen(size): sets client.view
//  lit(on): lights every tile with a big lamp in the middle of the ship
//  out(on): moves the player to the host or back on board

#define LIGHTING_PLANE 10
#ifdef BIG
#define MIDDLE 32
#define HALF 15
#else
#define MIDDLE 20
#define HALF 4
#endif

/world
	view = 7
	maxx = MIDDLE * 2
	maxy = MIDDLE * 2
	maxz = 2
	fps = 20
	turf = /turf/host
	mob = /mob/player

/turf/host
	icon = 'tiles.dmi'
	icon_state = "ship"
	color = "#0000ff"

/turf/ship
	icon = 'tiles.dmi'
	icon_state = "ship"

/mob/player
	icon = null
	see_invisible = 25

/atom/movable/screen/lighting
	plane = LIGHTING_PLANE
	blend_mode = BLEND_MULTIPLY
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"

/obj/lamp

var/datum/od_grid/ship
var/spin_run = 0

/world/New()
	..()
	od_light_plane(LIGHTING_PLANE, 0.01)
	od_sight_picture_choice(TRUE)
	__od_level_bounds(2, MIDDLE - HALF, MIDDLE - HALF, MIDDLE + HALF, MIDDLE + HALF)
	for(var/turf/T in block(locate(MIDDLE - HALF, MIDDLE - HALF, 2), locate(MIDDLE + HALF, MIDDLE + HALF, 2)))
#ifdef NOTCH
		if(T.x > MIDDLE + 1 && T.y > MIDDLE + 1)
			continue
#endif
		new /turf/ship(T)
	ship = new /datum/od_grid(2, 1)
	ship.collide = FALSE
	ship.place(MIDDLE, MIDDLE, 0)

/mob/player/Login()
	..()
	client.screen += new /atom/movable/screen/lighting
	loc = locate(MIDDLE, MIDDLE, 2)

/mob/verb/pose(angle as num, dx as num, dy as num)
	ship.place(MIDDLE + dx, MIDDLE + dy, angle)

/mob/verb/spin(from as num, step as num, dx as num, dy as num)
	set waitfor = FALSE
	var/run = ++spin_run
	var/x = 0
	var/y = 0
	while(step && run == spin_run)
		x = x + dx - round(x + dx)
		y = y + dy - round(y + dy)
		ship.place(MIDDLE + x, MIDDLE + y, from)
		from += step
		sleep(world.tick_lag)

/mob/verb/seen(size as text)
	client.view = size

/mob/verb/lit(on as num)
	var/static/obj/lamp/lamp
	if(!lamp)
		lamp = new(locate(MIDDLE, MIDDLE, 2))
		for(var/turf/T in world)
			od_light_tile(T, TRUE)
	od_set_light(lamp, on ? 14 : 0, on ? 6 : 0, "#FFFFFF")

/mob/verb/out(on as num)
	loc = on ? locate(MIDDLE - 7, MIDDLE, 1) : locate(MIDDLE, MIDDLE, 2)
