// A ship that climbs and descends over a ground map (OD only): /datum/od_grid height, climb(), change_host().
// Level 1 is the ground, level 2 what is over it: open air that shows the ground (its vis_contents), a roof over each
// building, solid rock over the cave. Level 3 stands for the orbit.
//
// Keys: W/S forward/back, A/D sideways, Q/E turn, Space brake. "Forward" is the ship's own north (the yellow nose).
//   R / F (hold)  up / down. At the top of level 1 the ship goes on into level 2
//   L             land: down to the ground, square to the map; on a roof if all of the ship is over it. Again: take off
//   O             leave for orbit: up to the top and gone. Again: come back down over the red pad
//   V             on board / on the ground near the ship
//   T             up on the roof of the building
//   M             a map with one level only (the ship is drawn up to 1.5x) or with two (1.25x a level)
// Verbs for the tests are at the end.
/world
	maxx = 60
	maxy = 60
	maxz = 3
	fps = 20
	view = 7
	turf = /turf/grass
	mob = /mob/pilot

/turf
	icon = 'tiles.dmi'

/turf/grass
	icon_state = "grass1"

/turf/grass/New()
	..()
	icon_state = "grass[1 + (x * 7 + y * 13 + x * y) % 3]"

/turf/dirt
	icon_state = "dirt"

/turf/pad
	icon_state = "pad"

/turf/pad/blue
	icon_state = "pad2"

/turf/rock
	icon_state = "rock"
	density = 1
	opacity = 1

/turf/wall
	icon_state = "wall"
	density = 1
	opacity = 1

/turf/room
	icon_state = "room"

/turf/air
	icon_state = "haze"

/turf/roof
	icon_state = "roof"

/turf/stars
	icon_state = "stars"

/turf/ship
	icon_state = "deck"

/turf/ship/hull
	icon_state = "hull"
	density = 1
	opacity = 1

/turf/ship/glass
	icon_state = "glass"
	density = 1

/turf/ship/engine
	icon_state = "engine"
	density = 1
	opacity = 1

/turf/ship/nose
	icon_state = "nose"
	density = 1

/turf/ship/tail
	icon_state = "tail"

/obj
	icon = 'tiles.dmi'
	var/anchored = 0

/obj/crate
	icon_state = "crate"
	density = 1

/obj/tank
	icon_state = "tank"
	density = 1
	anchored = 1

/obj/tree
	icon_state = "tree"
	density = 1
	anchored = 1
	layer = 5
	plane = 1

/obj/console
	icon_state = "console"
	anchored = 1
	layer = 2.5

/mob
	icon = 'tiles.dmi'
	layer = 4
	plane = 1

/mob/marine
	icon_state = "marine"

/mob/xeno
	icon_state = "xeno"

/mob/pilot
	icon_state = "pilot"

/obj/status
	screen_loc = "1,1"
	maptext_width = 480
	maptext_height = 64
	plane = 20

#define GROUND 1
#define AIR 2
#define ORBIT 3
#define HOVER 0.25
#define CEILING 0.75
#define LEVEL_TIME 5

var/datum/od_grid/tad/ship
var/obj/status/status_text = new
var/list/held = list()
var/list/ship_shape = list(
	"..HNH..",
	".HGCGH.",
	"HHDDDHH",
	"GDDDDDG",
	"HDDDDDH",
	"GDDDDDG",
	"HDDDDDH",
	"HEHTHEH")
// Level 1: buildings (walls round the edge, a door) and a cave (rock all round, one way in)
var/list/buildings = list(list(18, 36, 30, 47, 23, 36), list(41, 34, 50, 42, 45, 34))
var/list/caves = list(list(43, 12, 54, 25, 43, 18), list(8, 12, 14, 19, 14, 15))

/datum/od_grid/tad
	low_height = 0.1
	max_speed = 7
	thrust = 4
	turn_thrust = 120
	max_turn = 70
	damping = 0.4
	no_fly_over = list(/turf/stars)
	var/two_levels = 1
	var/landed = 1
	// "" the pilot flies, "land", "leave" and "arrive" go on by themselves, "orbit"
	var/order = ""
	var/note = "landed"

/datum/od_grid/tad/proc/top_level()
	return two_levels ? AIR : GROUND

/datum/od_grid/tad/proc/set_levels(two)
	two_levels = two
	top_scale = two ? 1.25 : 1.5

/// How long the rest of the level takes, up (1) or down (0)
/datum/od_grid/tad/proc/go(target)
	climb(target, abs(target - height) * LEVEL_TIME)

#define CLEAR 0
#define BLOCKED 1
#define ON_ROOF 2
/// On level 2: the way down is clear, blocked, or there is roof under all of the ship
/datum/od_grid/tad/proc/look_down()
	var/roofs = 0
	var/open = 0
	var/blocked = 0
	for(var/turf/T in turfs)
		var/turf/under = get_host_turf(T)
		if(!istype(under, /turf/air))
			roofs++
			continue
		open++
		under = locate(under.x, under.y, GROUND)
		if(under.density)
			blocked++
	if(!roofs && !blocked)
		return CLEAR
	return open ? BLOCKED : ON_ROOF

/datum/od_grid/tad/proc/over(z)
	if(z == AIR)
		change_host(AIR, 0)
		below_z = GROUND
	else
		below_z = 0
		change_host(GROUND, 1)

/// The pilot's R and F
/datum/od_grid/tad/proc/lift(dir)
	if(order || landed)
		return
	if(dir > 0)
		if(host_z == top_level())
			go(max(height, CEILING))
		else
			go(1)
	else if(dir < 0)
		go(0)
	else
		climb(height)

/datum/od_grid/tad/on_height(at)
	var/up = order == "leave" || (!order && key_held("r"))
	var/down = order == "land" || order == "arrive" || (!order && key_held("f"))
	if(up && at >= 1 && host_z == GROUND && two_levels)
		over(AIR)
		if(order)
			go(1)
		else
			lift(1)
	else if(down && at <= 0 && host_z == AIR)
		var/below = look_down()
		if(below != CLEAR)
			if(below == ON_ROOF && order == "land")
				landed = 1
				note = "landed on the roof"
			else
				note = "a roof is in the way"
			order = ""
			return
		over(GROUND)
		go(order == "arrive" ? HOVER : 0)
	else if(order == "arrive" && at <= HOVER)
		order = ""
		note = "hovering"
	else if(order == "leave" && at >= 1)
		order = "orbit"
		note = "in orbit"
		below_z = 0
		set_velocity()
		change_host(ORBIT, 0)
	else if(order == "land" && at <= 0)
		order = ""
		landed = 1
		note = "landed"

/datum/od_grid/tad/proc/land()
	if(order)
		return
	if(landed)
		landed = 0
		note = "hovering"
		go(HOVER)
		return
	set_input()
	// 7 by 8 tiles: turned a quarter it sits half a tile over the other way
	var/heading = round(angle, 90)
	if(heading % 180)
		place(round(x - 0.5, 1) + 0.5, round(y, 1), heading)
	else
		place(round(x, 1), round(y - 0.5, 1) + 0.5, heading)
	order = "land"
	note = "landing"
	go(0)

/datum/od_grid/tad/proc/orbit()
	if(order == "orbit")
		order = "arrive"
		note = "coming down"
		if(two_levels)
			change_host(AIR, 1)
			below_z = GROUND
		else
			change_host(GROUND, 1)
		place(30, 30.5, 30)
		shadow = 0
		go(two_levels ? 0 : HOVER)
		return
	if(order)
		return
	landed = 0
	set_input(brake = 1)
	order = "leave"
	note = "leaving"
	go(1)

/// The shadow comes and goes with a ship that is above everything
/datum/od_grid/tad/proc/shade()
	if(order == "leave" && host_z == top_level())
		shadow = min(0.45, max(0, (1 - height) * 1.5))
	else if(order == "arrive" && host_z == top_level())
		shadow = min(0.45, max(0, (1 - height) * 1.5))
	else
		shadow = 0.45

/world/New()
	..()
	build()
	spawn(0)
		while(1)
			ship.shade()
			show_status()
			sleep(world.tick_lag)

/proc/show_status()
	var/where = ship.host_z == ORBIT ? "in orbit" : "level [ship.host_z], height [round(ship.height * 100)]%"
	status_text.maptext = "<span style='color:#e8e8e8;-dm-text-outline:1px black'>[ship.note]: [where], heading [round(ship.angle)], speed [round(ship.speed, 0.1)]<br>WASD fly, Q/E turn, Space brake, R/F up/down, L land, O orbit, V ship/ground, T roof, M levels</span>"

/proc/walls(list/box, wall_type, floor_type)
	for(var/turf/T in block(locate(box[1], box[2], GROUND), locate(box[3], box[4], GROUND)))
		var/edge = T.x == box[1] || T.x == box[3] || T.y == box[2] || T.y == box[4]
		if(edge && !(T.x == box[5] && T.y == box[6]))
			new wall_type(T)
		else
			new floor_type(T)

/proc/build_air()
	for(var/turf/T in block(locate(1, 1, AIR), locate(60, 60, AIR)))
		var/turf/air/A = new /turf/air(T)
		A.vis_contents += locate(A.x, A.y, GROUND)
	for(var/list/B in buildings)
		for(var/turf/T in block(locate(B[1], B[2], AIR), locate(B[3], B[4], AIR)))
			T.vis_contents.Cut()
			new /turf/roof(T)
	for(var/list/C in caves)
		for(var/turf/T in block(locate(C[1], C[2], AIR), locate(C[3], C[4], AIR)))
			T.vis_contents.Cut()
			new /turf/rock(T)

/proc/build()
	for(var/turf/T in block(locate(1, 1, ORBIT), locate(60, 60, ORBIT)))
		new /turf/stars(T)
	for(var/turf/T in block(locate(1, 28, GROUND), locate(60, 30, GROUND)))
		new /turf/dirt(T)
	for(var/turf/T in block(locate(38, 1, GROUND), locate(39, 60, GROUND)))
		new /turf/dirt(T)
	for(var/list/B in buildings)
		walls(B, /turf/wall, /turf/room)
	for(var/list/C in caves)
		walls(C, /turf/rock, /turf/dirt)
	new /turf/pad(locate(30, 30, GROUND))
	new /turf/pad/blue(locate(26, 24, GROUND))
	for(var/list/at in list(list(23, 26), list(24, 26), list(36, 33), list(33, 20), list(22, 39), list(46, 38), list(41, 28), list(48, 18), list(18, 24)))
		new /obj/crate(locate(at[1], at[2], GROUND))
	for(var/list/at in list(list(37, 24), list(37, 25), list(24, 33), list(15, 30), list(48, 33)))
		new /obj/tank(locate(at[1], at[2], GROUND))
	for(var/list/at in list(list(21, 22), list(25, 19), list(36, 38), list(33, 38), list(16, 34), list(43, 30), list(28, 15), list(35, 14), list(10, 24), list(50, 26), list(33, 46), list(14, 42)))
		new /obj/tree(locate(at[1], at[2], GROUND))
	for(var/list/at in list(list(36, 29), list(35, 27), list(24, 29), list(22, 31)))
		new /mob/marine(locate(at[1], at[2], GROUND))
	for(var/list/at in list(list(40, 31), list(19, 27), list(25, 40), list(49, 20)))
		new /mob/xeno(locate(at[1], at[2], GROUND))

	var/list/turfs = list()
	for(var/row = 1 to ship_shape.len)
		var/line = ship_shape[row]
		for(var/col = 1 to length(line))
			var/turf/T = locate(26 + col, 35 - row, GROUND)
			switch(copytext(line, col, col + 1))
				if("H") turfs += new /turf/ship/hull(T)
				if("G") turfs += new /turf/ship/glass(T)
				if("E") turfs += new /turf/ship/engine(T)
				if("N") turfs += new /turf/ship/nose(T)
				if("T") turfs += new /turf/ship/tail(T)
				if("D") turfs += new /turf/ship(T)
				if("C")
					T = new /turf/ship(T)
					turfs += T
					new /obj/console(T)
	new /mob/marine(locate(28, 30, GROUND))
	ship = new /datum/od_grid/tad(locate(27, 27, GROUND), locate(33, 34, GROUND), turfs)
	ship.set_levels(1)
	build_air()
	ship.undock()

/mob/pilot/Login()
	..()
	client.fps = 60
	client.screen += status_text
	seat()

/mob/proc/seat()
	loc = locate(30, 32, ship.ship_z)

/mob/proc/ground()
	var/turf/T = locate(min(55, max(5, round(ship.x) + 5)), min(55, max(5, round(ship.y) - 6)), GROUND)
	while(T.density && T.y > 2)
		T = get_step(T, SOUTH)
	loc = T

/client/verb/KeyDown(key as text)
	set instant = 1
	set hidden = 1
	key = lowertext(key)
	if(held[key])
		return
	held[key] = 1
	switch(key)
		if("l") ship.land()
		if("o") ship.orbit()
		if("m")
			if(!ship.order && ship.host_z == GROUND)
				ship.set_levels(!ship.two_levels)
				ship.note = ship.two_levels ? "two levels" : "one level"
		if("t") mob.loc = locate(24, 41, AIR)
		if("v")
			if(mob.z == ship.ship_z)
				mob.ground()
			else
				mob.seat()
	apply_keys(key)

/client/verb/KeyUp(key as text)
	set instant = 1
	set hidden = 1
	held -= lowertext(key)
	apply_keys(lowertext(key))

/client/Move()
	return 0

/proc/key_held(k)
	return held[k] ? 1 : 0

/proc/apply_keys(key)
	if(ship.landed || (ship.order && ship.order != "arrive"))
		return
	ship.set_input(key_held("w") - key_held("s"), key_held("d") - key_held("a"), key_held("q") - key_held("e"), key_held("space"))
	if(key == "r" || key == "f")
		ship.lift(key_held("r") - key_held("f"))

// For the tests
/mob/verb/pose(x as num, y as num, a as num, h as num)
	ship.landed = 0
	ship.note = "hovering"
	ship.order = ""
	ship.set_input()
	ship.place(x, y, a)
	ship.height = h
	world.log << "pose [ship.x] [ship.y] [ship.angle] [ship.height] [ship.host_z]"

/mob/verb/levels(n as num)
	ship.set_levels(n > 1)

/mob/verb/upper(on as num)
	ship.over(on ? AIR : GROUND)
	world.log << "upper [ship.host_z] [ship.height]"

/mob/verb/watch(x as num, y as num, z as num)
	loc = locate(x, y, z)

/mob/verb/board()
	seat()

/mob/verb/drift(vx as num, vy as num, w as num)
	ship.damping = 0
	ship.set_velocity(vx, vy, w)

/mob/verb/key(k as text, down as num)
	if(down)
		client.KeyDown(k)
	else
		client.KeyUp(k)

/mob/verb/climbto(h as num, seconds as num)
	ship.landed = 0
	ship.climb(h, seconds)

/mob/verb/hud(on as num)
	if(on)
		client.screen |= status_text
	else
		client.screen -= status_text

/mob/verb/rays(on as num)
	od_sight_rays(on)

/mob/verb/seeall(on as num)
	sight = on ? SEE_TURFS : 0

// The plain colours of the marks have to come through, and the walls of a ship at rest not hide them
/mob/verb/testlook()
	seeall(1)
	for(var/turf/air/T in block(locate(1, 1, AIR), locate(60, 60, AIR)))
		T.icon_state = null

/mob/verb/mark(x as num, y as num)
	new /turf/pad/blue(locate(x, y, GROUND))

/// Only this one is left
/mob/verb/markonly(x as num, y as num)
	for(var/turf/pad/blue/T in block(locate(1, 1, GROUND), locate(60, 60, GROUND)))
		new /turf/dirt(T)
	mark(x, y)

/mob/verb/crate(x as num, y as num)
	new /obj/crate(locate(x, y, GROUND))

/mob/verb/report()
	world.log << "report [ship.x] [ship.y] [ship.angle] [ship.height] [ship.host_z] [ship.order] [ship.landed]"

/obj/crate/Click(location, control, params)
	world.log << "click crate [x],[y],[z]"

/obj/console/Click(location, control, params)
	world.log << "click console [x],[y],[z]"

/turf/Click(location, control, params)
	world.log << "click turf [x],[y],[z] [type]"
