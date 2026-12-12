// SHUTTLE-4 (OD only): walk off and on a flying ship, bump by the hull, attach to the hull.
// Station: floor x 4-14, y 14-26 in walls, an open doorway at 15,20. Ship: turfs 20,20 to 26,23 of level 1 made a
// /datum/od_grid and flown (ship_z 2): walls round, an open hole in the west wall at 20,20, an airlock (obj, dense when
// shut) in the east wall at 26,20, the nose (yellow) at 23,23. At the start the ship sits with its pivot (23,20) at
// host 19,20: the hole is at host 16,20, one tile east of the station doorway.
// The player (white) starts on the station at 13,20. A bystander (magenta) waits in space at 30,20.
// Verbs: go dir (step()), put x y z, pose x y angle, vel vx vy, airlock 0|1, where, attach, detach.
// world.log lines "ev <proc> <x>,<y>,<z>" list the player's Exit / Enter / Exited / Entered / Cross / Crossed / Bump.
/world
	maxx = 40
	maxy = 40
	maxz = 1
	fps = 20
	view = 7
	turf = /turf/space
	mob = /mob/walker

/turf
	icon = 'tiles.dmi'

/turf/space
	icon_state = "space"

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

/turf/ship/nose
	icon_state = "nose"
	density = 1
	opacity = 1

/turf/Exit(atom/movable/M, atom/newloc)
	. = ..()
	if(M == walker)
		world.log << "ev Exit [x],[y],[z] [.]"

/turf/Enter(atom/movable/M, atom/oldloc)
	. = ..()
	if(M == walker)
		world.log << "ev Enter [x],[y],[z] [.]"

/turf/Exited(atom/movable/M, atom/newloc)
	..()
	if(M == walker)
		world.log << "ev Exited [x],[y],[z]"

/turf/Entered(atom/movable/M, atom/oldloc)
	..()
	if(M == walker)
		world.log << "ev Entered [x],[y],[z]"

/obj/airlock
	icon = 'tiles.dmi'
	icon_state = "airlock"
	density = 1
	opacity = 1
	anchored = 1
	layer = 3

// A mark on the floor (not dense): its Crossed() shows the player walked over it
/obj/mark
	icon = 'tiles.dmi'
	icon_state = "marker"
	layer = 2.1
	anchored = 1
	alpha = 0
	mouse_opacity = 0

/obj/mark/Crossed(atom/movable/M)
	if(M == walker)
		world.log << "ev Crossed [x],[y],[z]"

/obj/mark/Cross(atom/movable/M)
	. = ..()
	if(M == walker)
		world.log << "ev Cross [x],[y],[z]"

/mob/walker
	icon = 'tiles.dmi'
	icon_state = "mob"
	layer = 5
	glide_size = 8

/mob/walker/Bump(atom/A)
	world.log << "ev Bump [A.type] [A.x],[A.y],[A.z]"

/mob/bystander
	icon = 'tiles.dmi'
	icon_state = "bystander"
	layer = 4

// SHUTTLE-17: with autohold on, the walker takes hold of the moving hull it is next to (as a game does in space)
/datum/od_grid/walk
	var/autohold = 0

/datum/od_grid/walk/near_hull(mob/M, speed)
	if(autohold && M == walker)
		world.log << "near_hull [M.x],[M.y] [attach(M)]"

var/datum/od_grid/walk/ship
var/obj/airlock/airlock
var/mob/walker/walker
var/mob/bystander/bystander

/proc/build()
	for(var/turf/T in block(locate(3, 13, 1), locate(15, 27, 1)))
		if(T.x == 3 || T.x == 15 || T.y == 13 || T.y == 27)
			new /turf/station/wall(T)
		else
			new /turf/station(T)
	new /turf/station(locate(15, 20, 1))
	new /obj/mark(locate(15, 20, 1))

	for(var/turf/T in block(locate(20, 17, 1), locate(26, 23, 1)))
		if(T.x == 20 || T.x == 26 || T.y == 17 || T.y == 23)
			new /turf/ship/wall(T)
		else
			new /turf/ship(T)
	new /turf/ship(locate(20, 20, 1))
	new /obj/mark(locate(20, 20, 1))
	new /turf/ship(locate(26, 20, 1))
	airlock = new(locate(26, 20, 1))
	new /turf/ship/nose(locate(23, 23, 1))
	ship = new /datum/od_grid/walk(locate(20, 17, 1), locate(26, 23, 1))
	ship.max_speed = 8
	ship.undock()
	ship.place(19, 20, 0)
	bystander = new(locate(30, 20, 1))

/world/New()
	..()
	build()

/mob/walker/Login()
	..()
	walker = src
	client.fps = 60 // Frames between server ticks: the glide is filmed
	loc = locate(13, 20, 1)

/mob/verb/go(d as num)
	var/ok = step(src, d)
	world.log << "go [d] [ok] [x] [y] [z] [world.time]"

// The player's place in the world (host tiles) each tick for n ticks: "tr <tick> <x> <y> <z>" (SHUTTLE-14)
/mob/verb/trace(n as num)
	set waitfor = FALSE
	for(var/i in 1 to n)
		var/wx = x
		var/wy = y
		if(z == ship.ship_z)
			var/c = cos(ship.angle)
			var/s = sin(ship.angle)
			wx = ship.x + (x - 23) * c - (y - 20) * s
			wy = ship.y + (x - 23) * s + (y - 20) * c
		world.log << "tr [round(world.time / world.tick_lag)] [wx] [wy] [z]"
		sleep(world.tick_lag)

// A held key: a step each tick, as /tg/'s keyLoop does (SHUTTLE-12)
/mob/verb/hold(d as num, n as num)
	var/list/path = list()
	glide_size = 32 // A tile a tick, as /tg/ sets it from the move delay
	for(var/i in 1 to n)
		step(src, d)
		path += "[x],[y],[z]:[dir]"
		sleep(world.tick_lag)
	glide_size = 8
	world.log << "hold [jointext(path, " ")]"

/mob/verb/put(x as num, y as num, z as num)
	loc = locate(x, y, z)

/mob/verb/pose(x as num, y as num, a as num)
	ship.set_input()
	ship.place(x, y, a)
	world.log << "pose [ship.x] [ship.y] [ship.angle] [ship.ship_z]"

/mob/verb/vel(vx as num, vy as num)
	ship.set_velocity(vx, vy)
	world.log << "vel [vx] [vy] [world.time]"

// SHUTTLE-22: the ship drifts and turns (w degrees a second)
/mob/verb/spin(vx as num, vy as num, w as num)
	ship.set_velocity(vx, vy, w)
	world.log << "spin [vx] [vy] [w] [world.time]"

// SHUTTLE-22: n steps round the deck (ship 21,20 east 4, north 2, west 4, south 2), a step each delay ticks
/mob/verb/patrol(n as num, delay as num)
	set waitfor = FALSE
	var/list/dirs = list(4, 4, 4, 4, 1, 1, 8, 8, 8, 8, 2, 2)
	glide_size = 32 / delay
	for(var/i in 1 to n)
		step(src, dirs[(i - 1) % 12 + 1])
		sleep(world.tick_lag * delay)
	glide_size = 8
	world.log << "patrol done [x] [y] [z]"

/mob/verb/setfps(n as num)
	client.fps = n

// Steps west on the deck, a step each delay ticks, until a step takes it off the hull; then it drifts on at 2 tiles
// a second the way the step went in the world, as /tg/ starts a drift after a step into space. Stops after time ticks.
/mob/verb/stepoff(delay as num, time as num)
	set waitfor = FALSE
	glide_size = 32 / delay
	for(var/i in 1 to 8)
		var/a = ship.angle
		step(src, WEST)
		if(z != ship.ship_z)
			od_drift(src, -2 * cos(a), -2 * sin(a))
			break
		sleep(world.tick_lag * delay)
	sleep(world.tick_lag * time)
	od_drift_stop(src)
	glide_size = 8
	world.log << "stepoff done [x] [y] [z]"

// PHYS-2 / SHUTTLE-12: from tiles out in space west of the hole the walker floats in at speed (tiles a second, against
// the ship; the hull's velocity at the hole added) and stops on the deck as /tg/'s gravity stops a drift there
/mob/var/stop_on_deck = 0

/mob/walker/od_drift_step(turf/T, Dir)
	. = ..()
	if(. && stop_on_deck && istype(loc, /turf/ship))
		od_drift_stop(src, TRUE)

/mob/verb/floaton(tiles as num, speed as num, time as num)
	set waitfor = FALSE
	var/a = ship.angle
	var/turf/hole = ship.get_host_turf(locate(20, 20, ship.ship_z))
	var/turf/T = locate(round(hole.x - tiles * cos(a) + 0.5), round(hole.y - tiles * sin(a) + 0.5), 1)
	loc = T
	var/list/off = get_offset_world(T, locate(20, 20, ship.ship_z))
	// Aimed where the hole will be when it gets there (the ship drifts and turns)
	var/rx = T.x + off[1] - ship.x
	var/ry = T.y + off[2] - ship.y
	var/t = sqrt(off[1] ** 2 + off[2] ** 2) / speed
	var/ax
	var/ay
	for(var/n in 1 to 4)
		var/turned = ship.angular_velocity * t
		ax = ship.x + rx * cos(turned) - ry * sin(turned) + ship.vel_x * t - T.x
		ay = ship.y + rx * sin(turned) + ry * cos(turned) + ship.vel_y * t - T.y
		t = sqrt(ax * ax + ay * ay) / speed
	stop_on_deck = 1
	od_drift(src, ax / t, ay / t)
	sleep(world.tick_lag * time)
	stop_on_deck = 0
	od_drift_stop(src)
	world.log << "floaton done [x] [y] [z]"

/mob/verb/airlock(open as num)
	airlock.density = !open
	airlock.opacity = !open
	airlock.alpha = open ? 60 : 255

/mob/verb/where()
	world.log << "where [x] [y] [z] [ship.ship_z] [ship.x] [ship.y] [ship.angle] [bystander.x] [bystander.y] [bystander.z] [world.time]"

// By name, so the scene also builds where od_grid has no attach() (a "before" run)
/mob/verb/attach()
	world.log << "attach [hascall(ship, "attach") ? call(ship, "attach")(src) : 0]"

/mob/verb/detach()
	world.log << "detach [hascall(ship, "detach") ? call(ship, "detach")(src) : 0]"

/mob/verb/autohold(on as num)
	ship.autohold = on

/mob/verb/held()
	world.log << "held [(src in ship.attached) ? 1 : 0] [x] [y] [z]"

/mob/verb/bystander(x as num, y as num)
	bystander.loc = locate(x, y, 1)

// get_step() from a turf stays on its level (game code walks turfs: /tg/ lighting corners)
/mob/verb/turfstep()
	var/turf/A = get_step(locate(20, 20, ship.ship_z), WEST)
	var/turf/B = get_step(locate(15, 20, 1), EAST)
	world.log << "turfstep [A.x],[A.y],[A.z] [B.x],[B.y],[B.z]"
