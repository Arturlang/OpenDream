// Shuttle grids, stage 6 (OD only): collision and bounce. Fly the ship (keys as SS14: W/S forward/back, A/D strafe,
// Q/E turn, Space brake) into the station's walls (it bounces), into the red wall east (faster than 4 tiles/s it
// breaks the tile it hits and goes on slowed, slower it bounces), or into the small second ship (they push each
// other by mass). F docks at the station door when the status says "can dock: yes" (touch the wall by the door
// slowly first: the ship stops against it), and undocks. A crew mob (magenta) on board is thrown on a hard hit; the
// pilot in the seat is not. The status line shows the speed and the last impact.
// Verbs: leave, board, crash x y angle vx vy (place the ship and give it a velocity), dockpose q, dock, undock, stop,
// report.
/world
	maxx = 48
	maxy = 48
	maxz = 1
	fps = 20
	view = 9
	turf = /turf/space
	mob = /mob/pilot

/turf/space
	icon = 'tiles.dmi'
	icon_state = "space"

/turf/beacon
	icon = 'tiles.dmi'
	icon_state = "beacon"

/turf/station
	icon = 'tiles.dmi'
	icon_state = "stationfloor"

/turf/station/wall
	icon_state = "stationwall"
	density = 1
	opacity = 1

/turf/station/door
	icon_state = "stationdoor"

// Breaks when a ship hits it faster than 4 tiles/s
/turf/weakwall
	icon = 'tiles.dmi'
	icon_state = "stationwall"
	color = "#e05050"
	density = 1

/turf/ship
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/ship/wall
	icon_state = "wall"
	density = 1
	opacity = 1

/turf/ship/glass
	icon_state = "glass"
	density = 1

/turf/ship/nose
	icon_state = "nose"
	density = 1
	opacity = 1

/turf/ship/door
	icon_state = "shipdoor"

/turf/ship/other
	color = "#a0ffa0"

/obj/seat
	icon = 'tiles.dmi'
	icon_state = "seat"
	layer = 2.5

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "crate"

/mob/pilot
	icon = 'tiles.dmi'
	icon_state = "mob"
	layer = 5
	plane = 1

/mob/crew
	icon = 'tiles.dmi'
	icon_state = "mob"
	color = "#ff00ff"
	layer = 4

/obj/status
	screen_loc = "1,1"
	maptext_width = 600
	maptext_height = 32
	plane = 20

var/datum/od_grid/crash/ship
var/datum/od_grid/crash/other
var/turf/host_port
var/list/ports = list()
var/obj/seat/seat
var/mob/crew/crew
var/obj/status/status_text = new
var/list/held = list()
var/last_impact = "none"
var/last_throw = -1

/datum/od_grid/crash

// Beacons in space do not block a dock (they wait under the docked ship)
/datum/od_grid/crash/dock_blocked(turf/T)
	if(istype(T, /turf/beacon))
		return null
	return ..()

// The game decides what an impact does (SS14 ShuttleSystem.Impact: tiles break over an energy, mobs are thrown)
/datum/od_grid/crash/on_collide(datum/od_impact/I)
	last_impact = "[I.kind] at [round(I.speed, 0.1)] t/s"
	world.log << "impact [I.kind] [round(I.speed, 0.01)] [I.our_turf ? "[I.our_turf.x],[I.our_turf.y]" : "-"] [I.other_turf ? "[I.other_turf.x],[I.other_turf.y]" : "-"] [world.time]"
	if(I.kind == "turf" && istype(I.other, /turf/weakwall) && I.speed > 4)
		new /turf/space(I.other)
		last_impact += ", broke the wall"
		world.log << "broke [I.other_turf.x],[I.other_turf.y]"
		return TRUE

// Unbuckled mobs on board fly on as the ship stops: a step for each 2 tiles/s of speed lost, at most 3
/datum/od_grid/crash/after_collide(datum/od_impact/I)
	if(src != ship || last_throw == world.time)
		return
	var/a = angle
	var/lx = -(I.dv_x * cos(a) + I.dv_y * sin(a))
	var/ly = -(-I.dv_x * sin(a) + I.dv_y * cos(a))
	var/lost = sqrt(lx * lx + ly * ly)
	if(lost < 2 || !crew || crew.z != ship_z)
		return
	last_throw = world.time
	var/d = (abs(lx) >= abs(ly)) ? (lx > 0 ? EAST : WEST) : (ly > 0 ? NORTH : SOUTH)
	for(var/i = 1 to min(3, round(lost / 2)))
		step(crew, d)
	world.log << "thrown [d] [crew.x],[crew.y] [world.time]"

/proc/build()
	for(var/x = 4 to 44 step 8)
		for(var/y = 4 to 44 step 8)
			new /turf/beacon(locate(x, y, 1))
	// Station: floor x 4-14, y 16-28; walls round; the dock is a door in the east wall at 15,22
	for(var/turf/T in block(locate(3, 15, 1), locate(15, 29, 1)))
		if(T.x == 3 || T.x == 15 || T.y == 15 || T.y == 29)
			new /turf/station/wall(T)
		else
			new /turf/station(T)
	host_port = new /turf/station/door(locate(15, 22, 1))
	host_port.dir = EAST
	// The red wall, two tiles thick
	for(var/turf/T in block(locate(43, 12, 1), locate(44, 32, 1)))
		new /turf/weakwall(T)

	// The ship: x 30-36, y 20-24, the nose north, a door in each side
	for(var/turf/T in block(locate(30, 20, 1), locate(36, 24, 1)))
		if(T.x == 30 || T.x == 36 || T.y == 20 || T.y == 24)
			new /turf/ship/wall(T)
		else
			new /turf/ship(T)
	new /turf/ship/nose(locate(33, 24, 1))
	new /turf/ship/glass(locate(34, 24, 1))
	for(var/list/P in list(list(30, 22, WEST), list(32, 24, NORTH), list(36, 22, EAST), list(34, 20, SOUTH)))
		var/turf/ship/door/D = new(locate(P[1], P[2], 1))
		D.dir = P[3]
		ports += D
	seat = new(locate(33, 22, 1))
	new /obj/crate(locate(31, 21, 1))
	crew = new(locate(32, 23, 1))
	ship = new /datum/od_grid/crash(locate(30, 20, 1), locate(36, 24, 1))
	ship.fly_over = list(/turf/space, /turf/beacon) // Beacons are marks in space (SHUTTLE-16: no ship over other turfs)
	ship.max_speed = 8
	ship.thrust = 3
	ship.max_turn = 60
	ship.undock()

	// The second ship, 4x4, at rest
	for(var/turf/T in block(locate(24, 36, 1), locate(27, 39, 1)))
		if(T.x == 24 || T.x == 27 || T.y == 36 || T.y == 39)
			new /turf/ship/wall(T)
		else
			new /turf/ship/other(T)
	other = new /datum/od_grid/crash(locate(24, 36, 1), locate(27, 39, 1))
	other.undock()

/world/New()
	..()
	build()
	spawn(0)
		status_loop()

/proc/dock_port()
	var/best_reason = "no door"
	var/best_dist = 1e9
	for(var/turf/ship/door/D in ports)
		if(ship.can_dock(D, D.dir, host_port, EAST))
			return D
		var/turf/T = ship.get_host_turf(D)
		var/d = T ? get_dist(T, host_port) : 1e9
		if(d < best_dist)
			best_dist = d
			best_reason = ship.dock_reason
	return best_reason

/proc/status_loop()
	while(1)
		var/state = ship.docked ? "docked" : (ship.docking ? "docking" : "flying")
		var/can = "-"
		if(!ship.docked && !ship.docking)
			var/found = dock_port()
			can = istext(found) ? "no ([found])" : "yes (F)"
		status_text.maptext = "<span style='color:#d8d8d8'>[state], speed [round(ship.speed, 0.1)], last impact: [last_impact], can dock: [can]</span>"
		sleep(world.tick_lag)

/mob/pilot/Login()
	..()
	client.fps = 60 // Map frames between server ticks
	loc = seat.loc
	client.screen += status_text

/client/verb/KeyDown(key as text)
	set instant = 1
	set hidden = 1
	key = lowertext(key)
	held[key] = 1
	if(key == "f")
		if(ship.docked)
			ship.undock()
		else
			try_dock()
	apply_keys()

/client/verb/KeyUp(key as text)
	set instant = 1
	set hidden = 1
	held -= lowertext(key)
	apply_keys()

/proc/key_held(k)
	return held[k] ? 1 : 0

/proc/apply_keys()
	ship.set_input(key_held("w") - key_held("s"), key_held("d") - key_held("a"), key_held("q") - key_held("e"), key_held("space"))

/proc/try_dock()
	var/found = dock_port()
	if(istext(found))
		world.log << "dock refused: [found]"
		return
	var/turf/ship/door/D = found
	ship.dock(D, D.dir, host_port, EAST)
	world.log << "docking [world.time]"

/mob/verb/dock()
	try_dock()

/mob/verb/undock()
	world.log << "undock [world.time] [ship.undock()]"

/mob/verb/leave()
	loc = locate(12, 22, 1)

/mob/verb/board()
	loc = seat.loc

// SEE_TURFS: all turfs drawn, no shadows (SHUTTLE-7: a turned hull shades the floor behind it)
/mob/verb/seeturfs(on as num)
	sight = on ? SEE_TURFS : 0
	world.log << "seeturfs [on]"

/mob/verb/report()
	world.log << "report [ship.x] [ship.y] [ship.angle] [ship.vel_x] [ship.vel_y] [ship.angular_velocity] [ship.docked] [world.time]"

/mob/verb/stop()
	ship.set_input()
	ship.set_velocity()

/mob/verb/crash(x as num, y as num, a as num, vx as num, vy as num)
	ship.set_input()
	ship.place(x, y, a)
	ship.set_velocity(vx, vy)
	crew.loc = locate(seat.x - 1, seat.y + 1, seat.z) // On board where the ship's frame is now (a dock can move it)
	world.log << "crash [x] [y] [a] [vx] [vy] [world.time]"

// Ship pose for a dock of q quarter turns at the station door (its port at 16,22), not docked
/mob/verb/dockpose(q as num)
	var/turf/ship/door/D = port_for(q)
	var/rx = D.x - 33
	var/ry = D.y - 22
	var/a = q * 90
	ship.set_input()
	ship.place(16 - (rx * cos(a) - ry * sin(a)), 22 - (rx * sin(a) + ry * cos(a)), a)
	world.log << "dockpose [q] [ship.x] [ship.y] [ship.angle]"

/proc/port_for(q)
	for(var/turf/ship/door/D in ports)
		if(D.dir == turn(WEST, -q * 90))
			return D
