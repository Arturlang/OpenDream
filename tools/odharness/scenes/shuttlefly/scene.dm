// Shuttle grids, stage 3 (OD only): fly a small ship by hand over a host level.
// Keys as SS14's defaults: W/S thrust forward/back, A/D strafe left/right, Q/E turn left/right, Space brake.
// "Forward" is the ship's own north (the nose, yellow). The view turns with the ship while you are on board.
// Verbs: leave (stand on the host and watch), board (back to the seat), script (a set flight, for the tests),
// pose x y angle (put the ship there, stopped), stop.
// Host: space, green beacons every 8 tiles, grey wall blocks, a magenta obj (plane 5, layer 10) and a cyan mob at
// 30,22 under the scripted path. Ship: turfs 20,20 to 26,24 of level 1 made into a /datum/od_grid (ship_z 2).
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

/turf/hostwall
	icon = 'tiles.dmi'
	icon_state = "hostwall"
	density = 1
	opacity = 1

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

/obj/seat
	icon = 'tiles.dmi'
	icon_state = "seat"
	layer = 2.5

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "crate"

// Host atoms on a higher plane than the ship's floor: the ship must still draw over them
/obj/hostobj
	icon = 'tiles.dmi'
	icon_state = "hostobj"
	plane = 5
	layer = 10

/mob/hostmob
	icon = 'tiles.dmi'
	icon_state = "hostmob"
	plane = 5

/mob/pilot
	icon = 'tiles.dmi'
	icon_state = "mob"
	layer = 5
	plane = 1

/obj/status
	screen_loc = "1,1"
	maptext_width = 480
	maptext_height = 32
	plane = 20

var/datum/od_grid/ship
var/obj/status/status_text = new
var/list/held = list()

/proc/build()
	for(var/x = 4 to 44 step 8)
		for(var/y = 4 to 44 step 8)
			new /turf/beacon(locate(x, y, 1))
	for(var/turf/T in block(locate(10, 30, 1), locate(12, 32, 1)))
		new /turf/hostwall(T)
	for(var/turf/T in block(locate(34, 10, 1), locate(35, 14, 1)))
		new /turf/hostwall(T)
	new /obj/hostobj(locate(30, 22, 1))
	new /mob/hostmob(locate(31, 22, 1))

	for(var/turf/T in block(locate(20, 20, 1), locate(26, 24, 1)))
		if(T.x == 20 || T.x == 26 || T.y == 20 || T.y == 24)
			new /turf/ship/wall(T)
		else
			new /turf/ship(T)
	new /turf/ship/nose(locate(23, 24, 1))
	new /turf/ship/glass(locate(22, 24, 1))
	new /turf/ship/glass(locate(24, 24, 1))
	new /turf/ship/glass(locate(20, 22, 1))
	new /turf/ship/glass(locate(26, 22, 1))
	new /obj/seat(locate(23, 22, 1))
	new /obj/crate(locate(21, 21, 1))
	ship = new /datum/od_grid(locate(20, 20, 1), locate(26, 24, 1))
	ship.fly_over = list(/turf/space, /turf/beacon) // Beacons are marks in space (SHUTTLE-16: no ship over other turfs)
	ship.max_speed = 8
	ship.thrust = 3
	ship.turn_thrust = 90
	ship.max_turn = 60
	ship.undock() // Made docked where it was built (stage 4): now it flies

/world/New()
	..()
	build()
	spawn(0)
		status_loop()

/proc/status_loop()
	while(1)
		var/heading = round(ship.angle)
		status_text.maptext = "<span style='color:#d8d8d8'>speed [round(ship.speed, 0.1)] t/s, heading [heading], turn [round(ship.angular_velocity)] deg/s, at [round(ship.x, 0.1)],[round(ship.y, 0.1)]</span>"
		sleep(world.tick_lag)

/mob/pilot/Login()
	..()
	client.fps = 60 // Map frames between server ticks (client.fps 0 draws at world.fps, as BYOND)
	// SHUTTLE-7: walls shade across the hull; this scene checks places and the erase under the ship, not sight
	sight = SEE_TURFS | SEE_OBJS | SEE_MOBS
	loc = locate(23, 22, ship.ship_z)
	client.screen += status_text
	winset(client, "opendream_shuttlecam_ship", "parent=opendream_game;name=\"Ship up\";can-check=true;command=\".opendream shuttle_camera 0\"")
	winset(client, "opendream_shuttlecam_world", "parent=opendream_game;name=\"World up\";can-check=true;command=\".opendream shuttle_camera 1\"")

// Keys (the skin sends every key down and up)
/client/verb/KeyDown(key as text)
	set instant = 1
	set hidden = 1
	held[lowertext(key)] = 1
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

// The right-click menu only lists atoms with a verb
/mob/verb/look_at(atom/A in view())

/mob/verb/leave()
	loc = locate(23, 15, 1)

// SHUTTLE-11: a parallax-like screen holder (OD_MAP_TURN) with a star in its vis_contents, 3 tiles east of the view
// centre. In Ship up on a turned ship it turns about the view centre with the world; in World up it does not.
/obj/starhome
	screen_loc = "CENTER,CENTER"
	plane = 30
	mouse_opacity = 0
/obj/star
	icon = 'star.dmi'
	icon_state = "star"
	pixel_x = 96
	plane = 30
	mouse_opacity = 0

/mob/verb/stars(on as num)
	var/static/obj/starhome/home
	if(!home)
		home = new
		home.appearance_flags |= OD_MAP_TURN
		home.vis_contents += new /obj/star
	if(on)
		client.screen |= home
	else
		client.screen -= home

/mob/verb/board()
	loc = locate(23, 22, ship.ship_z)

/mob/verb/report()
	world.log << "report [ship.x] [ship.y] [ship.angle] [ship.speed] [ship.angular_velocity]"

/mob/verb/stop()
	ship.set_input()
	ship.set_velocity()

/mob/verb/pose(x as num, y as num, a as num)
	ship.set_input()
	ship.place(x, y, a)
	world.log << "pose [x] [y] [a]"

// SHUTTLE-5 camera films: a set drift (tiles/s, deg/s), or an input for some ticks
/mob/verb/drift(vx as num, vy as num, w as num)
	ship.set_input()
	ship.set_velocity(vx, vy, w)
	world.log << "drift [vx] [vy] [w]"

/mob/verb/thrust(forward as num, strafe as num, turn as num, ticks as num)
	ship.set_input(forward, strafe, turn)
	spawn(ticks * world.tick_lag)
		ship.set_input()

/mob/verb/watch(x as num, y as num)
	loc = locate(x, y, 1)

// The camera mode, as a game sets it: the OpenDream menu's choice by its id (session only)
/mob/verb/camera(mode as text)
	winset(src, "opendream_shuttlecam_[mode]", "is-checked=true")

// The camera mode the server reads for this player (od_shuttle_camera): a game turns the move keys by it
/mob/verb/camread()
	world.log << "camread [od_shuttle_camera(src)]"

/mob/verb/camlock(on as num)
	winset(src, "opendream_shuttlecam_ship", "is-disabled=[on ? "true" : "false"]")
	winset(src, "opendream_shuttlecam_world", "is-disabled=[on ? "true" : "false"]")

// The ship's walls see-through (1) or not (0): the outside is then seen all round from on board
/mob/verb/clearwalls(on as num)
	for(var/turf/ship/wall/W in block(locate(20, 20, ship.ship_z), locate(26, 24, ship.ship_z)))
		W.opacity = !on

// Plain sight (1): no SEE_TURFS|SEE_OBJS|SEE_MOBS, so what is drawn follows the sight rule
/mob/verb/plainsight(on as num)
	sight = on ? 0 : (SEE_TURFS | SEE_OBJS | SEE_MOBS)

/obj/hostobj/Click(location, control, params)
	world.log << "click hostobj [params]"

/turf/ship/nose/Click(location, control, params)
	world.log << "click nose [params]"

// A busy server: each few ticks one is long (tick_usage percent), so states come at uneven times, as in a full game
var/lag_usage = 0
var/lag_every = 3
/mob/verb/lag(usage as num, every as num)
	var/start = !lag_usage
	lag_usage = usage
	lag_every = max(1, every)
	if(!start || !usage)
		return
	spawn(0)
		var/n = 0
		while(lag_usage)
			if(++n % lag_every == 0)
				while(world.tick_usage < lag_usage)
					n += 0
			sleep(world.tick_lag)

// Key to pixel: a turn as a key starts it (the test runs it from the probe as the frame clock starts)
/mob/verb/turnpulse()
	world.log << "turnpulse [world.time]"
	ship.set_input(turn = 1)
	sleep(10)
	ship.set_input(brake = 1)
	sleep(20)
	ship.set_input()

// A set flight: each step is a number of ticks of one input. regress/shuttle_cases.py flies the same steps in its
// copy of the flight model and checks the end pose.
var/list/script_steps = list(
	list(20, 1, 0, 0, 0),
	list(10, 0, 0, 1, 0),
	list(10, 1, 0, 0, 0),
	list(10, 0, 1, 0, 0),
	list(30, 0, 0, 0, 1))

/mob/verb/script()
	ship.set_input()
	ship.place(23, 22, 0)
	world.log << "script start [world.time] [ship.x] [ship.y] [ship.angle]"
	for(var/list/step in script_steps)
		ship.set_input(step[2], step[3], step[4], step[5])
		for(var/i = 1 to step[1])
			sleep(world.tick_lag)
	ship.set_input()
	world.log << "script done [world.time] [ship.x] [ship.y] [ship.angle] [ship.speed] [ship.angular_velocity]"
