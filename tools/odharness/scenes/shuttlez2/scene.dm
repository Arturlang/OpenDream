// As scenes/shuttlez, but the ship is built and flies on the deck above (level 2), whose hole of open space at x 10-24,
// y 18-26 shows the station below (client case shuttlez2, SHUTTLE-69: looking down through open space from on board).
// The shuttledock scene with the ship built far from the map's origin (client case shuttlesee, SHUTTLE-69).
// Shuttle grids, stage 4 (OD only): fly a small ship to a station and dock it.
// Keys as SS14's defaults: W/S thrust forward/back, A/D strafe left/right, Q/E turn left/right, Space brake.
// F: dock when the status says "can dock: yes" (the ship then moves the last bit by itself), undock when docked.
// The station's dock is its door in the east wall (host port, facing east). The ship has a door on each side
// (green); any of them can dock there: line it up with the station door, one tile out.
// Verbs: leave (stand in the station), board (back to the seat), dock, undock, dockpose q (put the ship at the dock
// pose for a dock of q quarter turns, not docked), forcedock q (place and dock at once), pose x y angle, stop, report.
/world
	maxx = 170
	maxy = 170
	maxz = 2
	fps = 20
	view = 9
	turf = /turf/space
	mob = /mob/pilot

/turf/space
	icon = 'tiles.dmi'
	icon_state = "space"

/turf/openspace
	icon = 'tiles.dmi'
	icon_state = "space"

/turf/openspace/New()
	..()
	vis_contents += locate(x, y, z - 1)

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

/obj/seat
	icon = 'tiles.dmi'
	icon_state = "seat"
	layer = 2.5

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "crate"

// Its dir frames are turns of each other: a docked ship looks the same as the ship drawn turned
/obj/arrow
	icon = 'tiles.dmi'
	icon_state = "arrow"
	dir = NORTH

/mob/pilot
	icon = 'tiles.dmi'
	icon_state = "mob"
	layer = 5
	plane = 1

/obj/status
	screen_loc = "1,1"
	maptext_width = 600
	maptext_height = 32
	plane = 20

var/datum/od_grid/ship
var/turf/host_port
var/list/ports = list()
var/obj/seat/seat
var/obj/status/status_text = new
var/list/held = list()

// The game's own rule for what blocks a dock: beacons in space do not (they wait under the docked ship)
/datum/od_grid/dock_blocked(turf/T)
	if(istype(T, /turf/beacon))
		return null
	return ..()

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
	// The deck above: floor, and the hole over the dock
	for(var/turf/T in block(locate(1, 1, 2), locate(48, 48, 2)))
		if(T.x >= 10 && T.x <= 24 && T.y >= 18 && T.y <= 26)
			new /turf/openspace(T)
		else
			new /turf/station(T)

	// Ship: x 150-156, y 150-154 (far from the map's origin, as /tg/ shuttles are), the nose north, a door in each
	// side (each faces out: its dir)
	for(var/turf/T in block(locate(150, 150, 2), locate(156, 154, 2)))
		if(T.x == 150 || T.x == 156 || T.y == 150 || T.y == 154)
			new /turf/ship/wall(T)
		else
			new /turf/ship(T)
	new /turf/ship/nose(locate(153, 154, 2))
	new /turf/ship/glass(locate(154, 154, 2))
	for(var/list/P in list(list(150, 152, WEST), list(152, 154, NORTH), list(156, 152, EAST), list(154, 150, SOUTH)))
		var/turf/ship/door/D = new(locate(P[1], P[2], 2))
		D.dir = P[3]
		ports += D
	seat = new(locate(153, 152, 2))
	new /obj/crate(locate(151, 151, 2))
	new /obj/arrow(locate(154, 152, 2))
	ship = new /datum/od_grid(locate(150, 150, 2), locate(156, 154, 2))
	ship.ss14 = 1 // A level sized to the ship, as /tg/'s
	ship.max_speed = 8
	ship.thrust = 3
	ship.turn_thrust = 90
	ship.max_turn = 60
	ship.undock() // Made docked where it was built: now it flies, at rest

/world/New()
	..()
	build()
	spawn(0)
		status_loop()

/proc/port_facing(dir)
	for(var/turf/ship/door/D in ports)
		if(D.dir == dir)
			return D

// The ship door that can dock now, else the reason of the nearest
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
		status_text.maptext = "<span style='color:#d8d8d8'>[state], can dock: [can], speed [round(ship.speed, 0.1)], heading [round(ship.angle)]</span>"
		sleep(world.tick_lag)

/mob/pilot/Login()
	..()
	client.fps = 60 // Map frames between server ticks (client.fps 0 draws at world.fps, as BYOND)
	loc = seat.loc
	client.screen += status_text

// Keys (the skin sends every key down and up)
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
	var/forward = key_held("w") - key_held("s")
	var/strafe = key_held("d") - key_held("a")
	var/turn = key_held("q") - key_held("e")
	ship.set_input(forward, strafe, turn, key_held("space"))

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

/mob/verb/report()
	world.log << "report [ship.x] [ship.y] [ship.angle] [ship.speed] [ship.angular_velocity] [ship.docked] [ship.ship_z]"

/mob/verb/stop()
	ship.set_input()
	ship.set_velocity()

/mob/verb/pose(x as num, y as num, a as num)
	ship.set_input()
	ship.place(x, y, a)
	world.log << "pose [x] [y] [a]"

// The ship door that docks at q quarter turns counterclockwise faces this way now (it ends up facing west)
/proc/port_for(q)
	return port_facing(turn(WEST, -q * 90))

// The pose of the ship in flight that a dock of q quarter turns puts it at (its port at 16,22)
/mob/verb/dockpose(q as num)
	var/turf/ship/door/D = port_for(q)
	var/cx = 0
	var/cy = 0
	var/list/turfs = ship.turfs
	for(var/turf/T in turfs)
		cx += T.x
		cy += T.y
	cx /= length(turfs)
	cy /= length(turfs)
	var/rx = D.x - cx
	var/ry = D.y - cy
	var/a = q * 90
	ship.set_input()
	ship.place(16 - (rx * cos(a) - ry * sin(a)), 22 - (rx * sin(a) + ry * cos(a)), a)
	world.log << "dockpose [q] [ship.x] [ship.y] [ship.angle]"

// For the client test: which turfs of a box the player's view() has, a row of 1 and 0 for each y (top first)
/mob/verb/viewlog(x1 as num, y1 as num, x2 as num, y2 as num)
	var/list/seen = view(src)
	var/list/rows = list()
	for(var/y = y2 to y1 step -1)
		var/row = ""
		for(var/x = x1 to x2)
			row += (locate(x, y, 1) in seen) ? "1" : "0"
		rows += row
	world.log << "viewlog [jointext(rows, " ")]"

/mob/verb/forcedock(q as num)
	var/turf/ship/door/D = port_for(q)
	world.log << "forcedock [q] [world.time] [ship.dock(D, D.dir, host_port, EAST, TRUE)]"

// dock_merge: 1 the old merge into the station level, 0 the ship is held as its own grid (SS14, drawn as turned)
/mob/verb/held(on as num)
	ship.dock_merge = on ? 0 : 1
	world.log << "held [on] [world.time]"

// Pure green maptext on the ship's crate (a label that must stay on its owner while the ship moves)
/mob/verb/label(on as num)
	for(var/obj/crate/C in world)
		C.maptext = on ? "<span style='color:#00ff00;font-size:14px'>MMMM</span>" : null
		C.maptext_width = 64
	// And a client image with magenta maptext on the seat, as /tg/'s chat messages over a speaker
	var/image/I = image(loc = seat)
	I.maptext = "<span style='color:#ff00ff;font-size:14px'>MMMM</span>"
	I.maptext_width = 64
	I.maptext_y = 20
	if(on)
		usr.client.images += I
	else
		usr.client.images.Cut()

// A cyan mob (white icon times its color) at x, y, z, shifted px pixels east, with a client image of blue maptext
// over it for the player (a chat message over a speaker)
/mob/other
	icon = 'tiles.dmi'
	icon_state = "mob"
	color = "#00ffff"
	layer = 4

var/mob/other/bystander
var/image/bystander_text

/mob/verb/bystander(x as num, y as num, z as num, px as num)
	if(!bystander)
		bystander = new
		bystander_text = image(loc = bystander)
		bystander_text.maptext = "<span style='color:#0000ff;font-size:14px'>MMMM</span>"
		bystander_text.maptext_width = 64
		bystander_text.maptext_y = 24
		usr.client.images += bystander_text
	bystander.loc = locate(x, y, z)
	bystander.pixel_x = px
	world.log << "bystander [bystander.x] [bystander.y] [bystander.z] [px]"

/mob/verb/vel(vx as num, vy as num, w as num)
	ship.set_velocity(vx, vy, w)
	world.log << "vel [vx] [vy] [w] [world.time]"

// /tg/'s "look up": the eye to the turf above the player (on 1), back to the player (on 0)
/mob/verb/lookup(on as num)
	client.eye = on ? locate(x, y, z + 1) : src
	world.log << "lookup [on] [client.eye]"

// The ship's objs in the player's view() (what the client must draw)
/mob/verb/seen()
	var/list/names = list()
	for(var/obj/O in view(client.view, client.eye))
		if(O.icon_state in list("crate", "seat", "arrow"))
			names += O.icon_state
	world.log << "seen [jointext(names, " ")] ."

// The turf at a station place in the world: the held ship's turf there, else the station's
/mob/verb/shipat(x as num, y as num)
	var/turf/T = locate_world(x, y, 2)
	world.log << "shipat [T ? "[T.x],[T.y],[T.z]" : "-"]"

/mob/verb/put(x as num, y as num, z as num)
	loc = locate(x, y, z)

/mob/verb/where()
	world.log << "where [x] [y] [z] [ship.ship_z] [ship.x] [ship.y] [ship.angle] [world.time]"

// The player's station place each tick for n ticks: "tr <tick> <x> <y> <z>"
/mob/verb/trace(n as num)
	set waitfor = FALSE
	for(var/i in 1 to n)
		var/turf/T = z == ship.ship_z ? ship.get_host_turf(loc) : loc
		world.log << "tr [round(world.time / world.tick_lag)] [T ? T.x : 0] [T ? T.y : 0] [z]"
		sleep(world.tick_lag)

// A held key: a step each tick, as /tg/'s keyLoop does
/mob/verb/hold(d as num, n as num)
	var/list/path = list()
	glide_size = 32
	for(var/i in 1 to n)
		step(src, d)
		path += "[x],[y],[z]:[dir]"
		sleep(world.tick_lag)
	glide_size = 8
	world.log << "hold [jointext(path, " ")]"
