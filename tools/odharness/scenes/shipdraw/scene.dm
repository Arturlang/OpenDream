// OD only. How a ship is drawn, from on board and from outside. A station (floor with some walls and crates) and an
// 11x9 ship over it, with walls round, a wall inside, an open hole in the west wall and things on board. The map is
// 60x60, the ship is level 2 at 15,16 to 25,24. The light plane (10) is there, so Line of sight can shade.
// Verbs:
//  pose(x, y, angle): puts the ship's middle (20,20) there
//  motion(vx, vy, w): its speed in tiles and degrees a second
//  board(x, y): the player goes to that turf of the ship
//  host(x, y): the player goes to that turf of the station
//  hold(x, y): the player goes to the station turf at that ship turf's place, and takes hold of the hull
//  letgo(): lets go of it
//  lamps(ship, station): two lamps on board, small ones when ship is 2, and two on the station, or
//    many small ones when station is 2
//  act(name): changes one thing, see below
//  fps(n): client.fps
//  patrol(n, delay): n steps round on the deck, one every delay ticks

#define LIGHTING_PLANE 10

/world
	maxx = 60
	maxy = 60
	maxz = 2
	fps = 20
	view = 7
	turf = /turf/station
	mob = /mob/walker

/turf
	icon = 'tiles.dmi'

/turf/station
	icon_state = "stationfloor"

/turf/station/wall
	icon_state = "stationwall"
	density = 1
	opacity = 1

/turf/ship
	icon_state = "floor"

/turf/ship/wall
	icon_state = "wall"
	density = 1
	opacity = 1

/turf/space
	icon_state = "space"

/obj/thing
	icon = 'tiles.dmi'
	icon_state = "nose"
	layer = 3
	anchored = 1

/obj/airlock
	icon = 'tiles.dmi'
	icon_state = "airlock"
	density = 1
	opacity = 1
	layer = 3
	anchored = 1

/obj/var/anchored = 0

/obj/lamp

/mob/walker
	icon = 'tiles.dmi'
	icon_state = "mob"
	layer = 5
	see_invisible = 25

/mob/bystander
	icon = 'tiles.dmi'
	icon_state = "bystander"
	layer = 4

/atom/movable/screen/lighting
	plane = LIGHTING_PLANE
	blend_mode = BLEND_MULTIPLY
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"

// As /tg/'s: a black tile under all the light, stretched over the view from its bottom left tile
/atom/movable/screen/backdrop
	icon = 'tiles.dmi'
	icon_state = "stationfloor"
	color = "#000000"
	plane = LIGHTING_PLANE
	layer = BACKGROUND_LAYER + 21
	screen_loc = "WEST,SOUTH to EAST,NORTH"

/atom/movable/screen/hud
	icon = 'tiles.dmi'
	icon_state = "stationfloor"
	color = list(0,0,0, 0,0,0, 0,0,0, 1,0,1)
	plane = 11
	screen_loc = "WEST+1,SOUTH+1"

/atom/movable/screen/hud/plane
	plane = 40
	screen_loc = "WEST+1,SOUTH+2"

var/datum/od_grid/ship
var/mob/walker/walker
var/obj/airlock/airlock
var/obj/thing/thing
var/mob/bystander/bystander
var/list/lamps = list()
var/list/small_lamps = list()

/world/New()
	..()
	od_light_plane(LIGHTING_PLANE, 0.01)
	od_sight_picture_choice(TRUE)
	for(var/turf/T in block(locate(1, 1, 2), locate(60, 60, 2)))
		new /turf/space(T)
	for(var/turf/T in block(locate(1, 1, 1), locate(60, 60, 1)))
		if(T.x % 9 == 4 && T.y % 9 < 4)
			new /turf/station/wall(T)
		else if(T.x % 5 == 1 && T.y % 6 == 2)
			new /obj/thing(T)
	__od_level_bounds(2, 15, 16, 25, 24)
	for(var/turf/T in block(locate(15, 16, 2), locate(25, 24, 2)))
		if(T.x == 15 && T.y == 20)
			new /turf/ship(T)
		else if(T.x == 15 || T.x == 25 || T.y == 16 || T.y == 24 || (T.x == 21 && T.y != 20))
			new /turf/ship/wall(T)
		else
			new /turf/ship(T)
	airlock = new(locate(21, 20, 2))
	thing = new(locate(18, 18, 2))
	new /obj/thing(locate(23, 22, 2))
	bystander = new(locate(18, 22, 2))
	new /mob/bystander(locate(23, 18, 2))
	ship = new /datum/od_grid(2, 1)
	ship.collide = FALSE
	ship.damping = 0
	ship.hold_on_grid = 1
	ship.place(30, 30, 0)
	for(var/list/place in list(list(17, 17, 2), list(23, 20, 2), list(36, 36, 1), list(33, 25, 1)))
		lamps += new /obj/lamp(locate(place[1], place[2], place[3]))
	for(var/turf/station/T in block(locate(8, 8, 1), locate(52, 52, 1)))
		if(T.x % 4 == 1 && T.y % 5 == 1 && !T.density)
			small_lamps += new /obj/lamp(T)

/mob/walker/Login()
	..()
	walker = src
	client.screen += new /atom/movable/screen/lighting
	client.screen += new /atom/movable/screen/backdrop
	client.screen += new /atom/movable/screen/hud
	client.screen += new /atom/movable/screen/hud/plane
	loc = locate(18, 20, 2)

/proc/put(mob/M, turf/T)
	ship.detach(M)
	var/old = M.animate_movement
	M.animate_movement = NO_STEPS
	M.loc = T
	M.animate_movement = old

/mob/verb/pose(x as num, y as num, a as num)
	ship.set_velocity(0, 0, 0)
	ship.place(x, y, a)
	world.log << "pose [ship.x] [ship.y] [ship.angle]"

/mob/verb/motion(vx as num, vy as num, w as num)
	ship.set_velocity(vx, vy, w)
	world.log << "motion [vx] [vy] [w]"

/mob/verb/board(x as num, y as num)
	put(src, locate(x, y, 2))
	world.log << "board [src.x] [src.y] [src.z]"

/mob/verb/host(x as num, y as num)
	put(src, locate(x, y, 1))
	world.log << "host [src.x] [src.y] [src.z]"

/mob/verb/hold(x as num, y as num)
	put(src, ship.get_host_turf(locate(x, y, 2)))
	var/held = ship.attach(src)
	world.log << "hold [held] [src.x] [src.y] [src.z]"

/mob/verb/letgo()
	ship.detach(src)
	world.log << "letgo [src.x] [src.y] [src.z]"

/mob/verb/lamps(aboard as num, station as num)
	for(var/turf/T in world)
		od_light_tile(T, TRUE)
	for(var/obj/lamp/L in lamps)
		var/on = L.z == 2 ? aboard : station
		var/range = L.z == 2 && aboard == 2 ? 2 : 6
		od_set_light(L, on ? range : 0, on ? 1 : 0, "#FFFFFF")
	for(var/obj/lamp/L in small_lamps)
		od_set_light(L, station == 2 ? 3 : 0, station == 2 ? 0.7 : 0, (L.x + L.y) % 3 ? "#FFE0A0" : "#A0C0FF")
	world.log << "lamps [aboard] [station]"

/mob/verb/act(name as text)
	switch(name)
		if("open")
			airlock.opacity = !airlock.opacity
			airlock.icon_state = airlock.opacity ? "airlock" : "floor"
		if("wall")
			var/turf/T = locate(21, 18, 2)
			if(T.density)
				new /turf/ship(T)
			else
				new /turf/ship/wall(T)
		if("move")
			step(thing, thing.x > 18 ? WEST : EAST)
		if("look")
			thing.color = thing.color ? null : "#80ff80"
		if("step")
			step(bystander, bystander.x > 18 ? WEST : EAST)
		if("gone")
			if(thing.loc)
				thing.loc = null
			else
				thing.loc = locate(18, 18, 2)
		if("spin")
			thing.transform = thing.transform ? null : matrix(30, MATRIX_ROTATE)
		if("station")
			var/turf/T = locate(30, 38, 1)
			if(T.density)
				new /turf/station(T)
			else
				new /turf/station/wall(T)
	world.log << "act [name]"

/mob/verb/fps(n as num)
	client.fps = n
	world.log << "fps [n]"

/mob/verb/patrol(n as num, delay as num)
	set waitfor = FALSE
	var/list/dirs = list(EAST, NORTH, WEST, SOUTH)
	glide_size = 32 / delay
	for(var/i in 1 to n)
		step(src, dirs[(i - 1) % 4 + 1])
		sleep(world.tick_lag * delay)
	glide_size = 8
	world.log << "patrol done [x] [y] [z]"
