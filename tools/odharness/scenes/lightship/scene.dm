// PERF-11 step 6 (OD only): engine light across a flying ship's hull (SHUTTLE-15's light part). The host is plain grey
// floor; the ship (host turfs 20,17 to 26,23 made a /datum/od_grid) has walls round, an open hole in its west wall at
// 20,20 and a lamp spot inside. The light plane (10) multiplies the game; the engine draws it (od_light_plane).
// Verb pose(angle): the ship turned by angle with its hole at host 30,30. Then:
//  - "out" lamp: on the host 2 tiles out from the hole (along the hole's outward side); "wall" lamp: 2 tiles out from
//    the hull wall tile 20,18; "in" lamp: on board at 22,20 (2 tiles in from the hole).
//  - Verbs lamps(out, wall, in) turn each on (1) or off (0); eye(on_board): 1 the viewer at ship 21,20 (just inside
//    the hole), 0 on the host 1 tile out from the hole, 2 on the host 1 tile out from the hull wall tile 20,18;
//    dyn(on): a moving light carried on board at 21,20 (walls stop it); drift(vx, vy, w): the ship moves and turns;
//    nudge(dx, dy, da): the ship jumps by that much; xray(on): the viewer sees through walls;
//    lightonly(on): a white plate under the light, so the frame is the light alone; docked(on): at pose 0 the ship
//    docks where it is (1) or flies again (0).
// The case reads the screen: the eye's tile is at the screen centre (the walker has no icon).

#define LIGHTING_PLANE 10

/world
	maxx = 60
	maxy = 60
	maxz = 1
	fps = 20
	view = 5
	turf = /turf/floor
	mob = /mob/walker

/turf/floor
	icon = 'light.dmi'
	icon_state = "floor"

/turf/ship
	icon = 'light.dmi'
	icon_state = "floor"

/turf/ship/wall
	icon_state = "wall"
	density = 1
	opacity = 1

/obj/lamp
	var/on = 0

/mob/walker
	invisibility = 101
	see_invisible = 25

/atom/movable/screen
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"

/atom/movable/screen/lighting
	plane = LIGHTING_PLANE
	blend_mode = BLEND_MULTIPLY

var/datum/od_grid/ship
/// The ship's turf objects (they keep their identity as the ship docks and flies; a dock moves its frame)
var/list/ship_turfs
var/turf/hole_turf
var/turf/wall_turf
var/obj/lamp/out_lamp
var/obj/lamp/wall_lamp
var/obj/lamp/in_lamp
var/on_board = 1

/world/New()
	..()
	for(var/turf/T in block(locate(20, 17, 1), locate(26, 23, 1)))
		if(T.x == 20 || T.x == 26 || T.y == 17 || T.y == 23)
			new /turf/ship/wall(T)
		else
			new /turf/ship(T)
	hole_turf = new /turf/ship(locate(20, 20, 1))
	in_lamp = new(locate(22, 20, 1))
	ship_turfs = block(locate(20, 17, 1), locate(26, 23, 1))
	hole_turf = locate(20, 20, 1)
	wall_turf = locate(20, 18, 1)
	out_lamp = new
	wall_lamp = new
	ship = new /datum/od_grid(locate(20, 17, 1), locate(26, 23, 1))
	ship.undock()
	od_light_plane(LIGHTING_PLANE, 0.01)
	od_light_plane(LIGHTING_PLANE, 0, 0, null, 1)
	pose_ship(0)

/// The host turf the ship turf (x, y) is over, or null
/proc/host_of(x, y)
	return ship.get_host_turf(locate(x, y, ship.ship_z))

/proc/pose_ship(angle)
	ship.set_input()
	ship.place(40, 40, angle)
	var/turf/hole = ship.get_host_turf(hole_turf)
	ship.place(40 + 30 - hole.x, 40 + 30 - hole.y, angle)
	// Outward from the hole: the host turf 2 tiles out, as the ship's own -x turned by angle (counterclockwise)
	var/dx = -cos(angle)
	var/dy = -sin(angle)
	out_lamp.loc = locate(round(30 + 2 * dx + 0.5), round(30 + 2 * dy + 0.5), 1)
	var/turf/wallt = ship.get_host_turf(wall_turf)
	wall_lamp.loc = locate(round(wallt.x + 2 * dx + 0.5), round(wallt.y + 2 * dy + 0.5), 1)
	world.log << "pose [angle] hole [hole.x],[hole.y] -> [ship.get_host_turf(hole_turf).x],[ship.get_host_turf(hole_turf).y] out [out_lamp.x],[out_lamp.y] wall [wall_lamp.x],[wall_lamp.y]"
	relight()

/proc/relight()
	for(var/obj/lamp/L in list(out_lamp, wall_lamp, in_lamp))
		od_set_light(L, L.on ? 5 : 0, L.on ? 1 : 0, "#FFFFFF")

/mob/walker/Login()
	..()
	client.screen += new /atom/movable/screen/lighting
	place_eye()

/proc/place_eye()
	var/mob/walker/W = locate() in world
	if(!W)
		return
	if(on_board == 1)
		W.loc = locate(21, 20, ship.ship_z)
	else if(on_board == 2)
		// On the host 1 tile out from the hull wall tile 20,18
		var/turf/wallt = ship.get_host_turf(wall_turf)
		W.loc = locate(round(wallt.x - cos(ship.angle) + 0.5), round(wallt.y - sin(ship.angle) + 0.5), 1)
	else
		W.loc = locate(round(30 - cos(ship.angle) + 0.5), round(30 - sin(ship.angle) + 0.5), 1)

/mob/verb/pose(angle as num)
	pose_ship(angle)
	place_eye()

/mob/verb/lamps(o as num, w as num, i as num)
	out_lamp.on = o
	wall_lamp.on = w
	in_lamp.on = i
	relight()

/mob/verb/eye(b as num)
	on_board = b
	place_eye()

// The ship drifts (tiles a second) and turns (degrees a second); drift(0, 0, 0) stops it
/mob/verb/drift(vx as num, vy as num, w as num)
	ship.set_velocity(vx, vy, w)

// The viewer sees through walls (1) or not (0): what is drawn then changes only by the light
/mob/verb/xray(on as num)
	sight = on ? (SEE_TURFS | SEE_OBJS | SEE_MOBS) : 0

// A white plate over the map under the light plane (1) or none (0): the frame is then the light alone
/obj/white_plate
	icon = 'light.dmi'
	icon_state = "floor"
	color = list(0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1)
	screen_loc = "SOUTHWEST to NORTHEAST"
	plane = 5

// Every turf seen: the plate of lightonly shows the light of tiles that are black in the game's picture
/mob/verb/seeall(on as num)
	sight = on ? (sight | SEE_TURFS) : (sight & ~SEE_TURFS)

/mob/verb/lightonly(on as num)
	for(var/obj/white_plate/W in client.screen)
		client.screen -= W
	if(on)
		client.screen += new /obj/white_plate

// The SS14 vision mode on (1) or off (0) (od_sight_rays)
/mob/verb/rays(on as num)
	od_sight_rays(on)

// At pose 0: the ship docks where it is, its hole on the host turf west of it (1), or flies again (0)
/mob/verb/docked(on as num)
	if(on)
		// By the hole's turf object: a dock folds the ship's frame into the host's, so its x, y change
		var/turf/hole = ship.get_host_turf(hole_turf)
		ship.dock(hole_turf, WEST, locate(hole.x - 1, hole.y, 1), EAST, 1)
	else
		ship.undock()
	world.log << "docked [ship.docked] reason [ship.dock_reason]"

// The next docked(1) holds the ship as its own grid (1, SS14 stage 4, dock_merge 0) or merges it (0, as before)
/mob/verb/held(on as num)
	ship.dock_merge = on ? 0 : 1

// The "in" lamp's light given its turf (od_set_light Turf, as tg's source_turf), set once: on (1) or off (0)
/mob/verb/fixlamp(on as num)
	od_set_light(in_lamp, on ? 5 : 0, on ? 1 : 0, "#FFFFFF", 1, 360, NORTH, 0, 0, in_lamp.loc)
	world.log << "fixlamp [on] at [in_lamp.x],[in_lamp.y],[in_lamp.z] lum here [od_lumcount(in_lamp.loc)]"

// The ship's turfs marked for the engine's light (od_light_tile), where they are now, as tg's lighting objects mark them
/mob/verb/masktiles()
	for(var/turf/T in ship_turfs)
		od_light_tile(T, TRUE)
	var/turf/first = ship_turfs[1]
	world.log << "masktiles [length(ship_turfs)] docked [ship.docked] first [first.x],[first.y],[first.z]"

// od_lumcount of host turf x, y to the log
/mob/verb/lum(x as num, y as num)
	world.log << "lum [x],[y] [od_lumcount(locate(x, y, 1))]"

// The ship jumps by dx, dy tiles and da degrees from where it is (sub-tile places for continuity checks)
/mob/verb/nudge(dx as num, dy as num, da as num)
	ship.place(ship.x + dx, ship.y + dy, ship.angle + da)

// A wall column on the host at x 12, y 24 to 36, with an open gap at 12,29; a lamp at 13,27 beside it; the viewer at
// 14,30 (1) - or all taken away (0). Light along a wall row and through a doorway, away from the ship.
/turf/floor/wall
	icon_state = "wall"
	density = 1
	opacity = 1

var/obj/lamp/col_lamp

/mob/verb/column(on as num)
	for(var/y in 24 to 36)
		var/turf/T = locate(12, y, 1)
		if(on && y != 29)
			new /turf/floor/wall(T)
		else
			new /turf/floor(T)
	if(!col_lamp)
		col_lamp = new(locate(13, 27, 1))
	od_set_light(col_lamp, on ? 5 : 0, on ? 1 : 0, "#FFFFFF")
	if(on)
		loc = locate(14, 30, 1)
	else
		place_eye()

// The column's lamp to host x, y; its light moved ox tiles east (as tg's wall lights, onto the wall they hang on)
/mob/verb/colamp(x as num, y as num, ox as num)
	col_lamp.loc = locate(x, y, 1)
	od_set_light(col_lamp, 5, 1, "#FFFFFF", 1, 360, NORTH, ox, 0)

// A moving light (od_set_light Dynamic, walls stop it) carried by a mob on board at 21,20 (just inside the hole)
/mob/carrier
	invisibility = 101

/obj/torch

var/mob/carrier/carrier
var/obj/torch/torch

/mob/verb/dyn(on as num)
	if(!carrier)
		carrier = new(locate(21, 20, ship.ship_z))
		torch = new(carrier)
	od_set_light(torch, on ? 5 : 0, on ? 1 : 0, "#FFFFFF", 1, 360, NORTH, 0, 0, null, carrier, 1, 0, 0, 1)

// One step in dir with glide_size gs (px a tick); frames drawn at 60 a second
/mob/verb/stepglide(dir as num, gs as num)
	client.fps = 60
	glide_size = gs
	step(src, dir)

// The viewer to host x, y at once (no glide)
/mob/verb/goto_xy(x as num, y as num)
	var/old = animate_movement
	animate_movement = NO_STEPS
	loc = locate(x, y, 1)
	animate_movement = old
