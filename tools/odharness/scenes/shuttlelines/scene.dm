// SHUTTLE-10 (OD only): lines across a flying ship's hull. Server-side checks; the client only joins.
// Map as scenes/shuttlesight: station floor x 5-15, y 14-26, an opaque wall column at x 13 with a gap at 13,23. Ship:
// turfs 20,17 to 26,23 of level 1 made a /datum/od_grid and flown (ship_z 2): walls round, a hole in the west wall at
// 20,20, a shut opaque dense airlock at 26,20. Pivot (23,20); place(19, 20, 0) puts ship x at host x - 4 ... (hole at
// host 16,20). Targets: "front" 15,20,1; "behind" 10,20,1; "aboard" ship 24,21.
// Verbs (world.log answers): pose x y a; lines (one "lines k=v ..." line); proj sx sy sz tx ty tz (a bullet as tg's:
// border to border, locate_world() + Move(), its heading turned at a change of level); throw sx sy sz tx ty tz (as tg's
// thrownthing: get_step_world(I, get_dir(I, T))); chase sx sy sz tx ty tz (walk_to); towards sx sy sz tx ty tz (walk_towards).
// PLAIN defined: the same checks with the builtins a game had before (to show the old results).
#ifdef PLAIN
#define get_step_world(R, D) get_step(R, D)
#define get_step_towards_world(R, T) get_step_towards(R, T)
#define locate_world(X, Y, Z) locate(X, Y, Z)
#define get_offset_world(R, T) list(T:x - R:x, T:y - R:y)
#endif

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

/obj/airlock
	icon = 'tiles.dmi'
	icon_state = "airlock"
	density = 1
	opacity = 1
	anchored = 1
	layer = 3

/mob/walker
	icon = 'tiles.dmi'
	icon_state = "mob"
	density = 0
	layer = 5

/mob/target
	icon = 'tiles.dmi'
	icon_state = "bystander"
	layer = 4

/mob/chaser
	icon = 'tiles.dmi'
	icon_state = "mob"
	layer = 4

var/datum/od_grid/ship
var/list/targets = list()

/proc/build()
	for(var/turf/T in block(locate(5, 14, 1), locate(15, 26, 1)))
		if(T.x == 13 && T.y != 23)
			new /turf/station/wall(T)
		else
			new /turf/station(T)

	for(var/turf/T in block(locate(20, 17, 1), locate(26, 23, 1)))
		if(T.x == 20 || T.x == 26 || T.y == 17 || T.y == 23)
			new /turf/ship/wall(T)
		else
			new /turf/ship(T)
	new /turf/ship(locate(20, 20, 1))
	new /turf/ship(locate(26, 20, 1))
	new /obj/airlock(locate(26, 20, 1))
	target("aboard", 24, 21)
	ship = new /datum/od_grid(locate(20, 17, 1), locate(26, 23, 1))
	ship.undock()
	ship.place(19, 20, 0)
	target("front", 15, 20)
	target("behind", 10, 20)

/proc/target(name, x, y)
	var/mob/target/M = new(locate(x, y, 1))
	M.name = name
	targets[name] = M

/world/New()
	..()
	build()

/mob/walker/Login()
	..()
	loc = locate(6, 25, 1)

/mob/verb/pose(x as num, y as num, a as num)
	ship.set_input()
	ship.place(x, y, a)
	world.log << "pose [ship.x] [ship.y] [ship.angle] [ship.ship_z]"

/proc/at(atom/A)
	return A ? "[A.x],[A.y],[A.z]" : "null"

/proc/T(x, y, z)
	return locate(x, y, z == 2 ? ship.ship_z : z)

/proc/get_turf(atom/A)
	return isturf(A) ? A : A?.loc

/proc/opaque(turf/T)
	if(!T || T.opacity)
		return TRUE
	for(var/atom/movable/A in T)
		if(A.opacity)
			return TRUE
	return FALSE

// tg's can_see() (code/__HELPERS/atoms.dm) with the world step
/proc/line_see(atom/source, atom/target, length = 15)
	var/turf/current = get_turf(source)
	var/turf/target_turf = get_turf(target)
	if(get_dist(source, target) > length)
		return 0
	if(current == target_turf)
		return 1
	var/steps = 1
	current = get_step_towards_world(current, target_turf)
	while(current != target_turf)
		if(!current || steps > length || opaque(current))
			return 0
		current = get_step_towards_world(current, target_turf)
		steps++
	return 1

/mob/verb/lines()
	var/mob/front = targets["front"]
	var/mob/behind = targets["behind"]
	var/turf/b21 = T(21, 20, 2)
	var/list/off = get_offset_world(b21, front)
	var/list/out = list(
		"see_out=[line_see(b21, front)]",
		"see_in=[line_see(front, b21)]",
		"see_wall=[line_see(b21, behind)]",
		"see_wall_back=[line_see(behind, b21)]",
		"see_airlock=[line_see(T(15, 20, 1), T(24, 20, 1))]",
		"see_hull=[line_see(T(15, 22, 1), T(24, 22, 1))]",
		"see_hole=[line_see(T(15, 20, 1), T(23, 20, 2))]",
		"step_out=[at(get_step_world(T(20, 20, 2), WEST))]",
		"step_in=[at(get_step_world(T(15, 20, 1), EAST))]",
		"step_hull=[at(get_step_world(T(15, 21, 1), EAST))]",
		"step_turf=[at(get_step(T(15, 20, 1), EAST))]",
		"loc_hull=[at(locate_world(18, 20, 1))]",
		"loc_off=[at(locate_world(10, 10, ship.ship_z))]",
		"off=[off ? "[round(off[1], 0.01)],[round(off[2], 0.01)]" : "null"]",
		"dir=[get_dir(b21, front)]",
		"dir_back=[get_dir(front, b21)]")
	world.log << "lines [jointext(out, " ")]"

/proc/frame_angle(z)
	return (ship && z == ship.ship_z && !ship.docked) ? ship.angle : 0

/obj/shot
	icon = 'tiles.dmi'
	icon_state = "mob"
	density = 1
	var/atom/hit

/obj/shot/Bump(atom/A)
	hit = A

// A bullet as tg's /obj/projectile/process_movement: border to border in its level's frame. At a change of level its
// heading and its place in the turf turn by the difference of the frames: a straight line in the world.
/mob/verb/proj(sx as num, sy as num, sz as num, tx as num, ty as num, tz as num)
	var/turf/from = T(sx, sy, sz)
	var/atom/target = T(tx, ty, tz)
	for(var/mob/target/M in target)
		target = M
	var/obj/shot/B = new(from)
	var/list/off = get_offset_world(from, target)
	var/heading = arctan(off[1], off[2])
	var/fx = 0
	var/fy = 0
	var/dev = 0
	var/n = 0
	while(n++ < 40 && !B.hit)
		var/c = cos(heading)
		var/s = sin(heading)
		var/tx2 = c > 1e-6 ? (0.5 - fx) / c : (c < -1e-6 ? (-0.5 - fx) / c : 1e9)
		var/ty2 = s > 1e-6 ? (0.5 - fy) / s : (s < -1e-6 ? (-0.5 - fy) / s : 1e9)
		var/d = min(tx2, ty2)
		var/stepx = tx2 <= d + 1e-6 ? (c > 0 ? 1 : -1) : 0
		var/stepy = ty2 <= d + 1e-6 ? (s > 0 ? 1 : -1) : 0
		fx += c * d
		fy += s * d
		var/turf/next = locate_world(B.x + stepx, B.y + stepy, B.z)
		if(!next)
			break
		var/oldz = B.z
		if(!B.Move(next))
			if(!B.hit)
				B.hit = next
			break
		fx -= stepx
		fy -= stepy
		if(B.z != oldz)
			var/da = frame_angle(oldz) - frame_angle(B.z)
			heading += da
			var/rx = fx * cos(da) - fy * sin(da)
			fy = fx * sin(da) + fy * cos(da)
			fx = rx
		// The bullet's point in the frame of its start, off the start-target line
		var/list/p = get_offset_world(from, B)
		var/db = frame_angle(B.z) - frame_angle(from.z)
		var/px = p[1] + fx * cos(db) - fy * sin(db)
		var/py = p[2] + fx * sin(db) + fy * cos(db)
		var/len = sqrt(off[1] ** 2 + off[2] ** 2)
		dev = max(dev, abs(px * off[2] - py * off[1]) / len)
		if(target in B.loc)
			B.hit = target
	world.log << "proj hit=[B.hit ? B.hit.name : "none"] at=[at(B.hit)] last=[at(B)] dev=[round(dev, 0.01)] n=[n]"
	del B

/obj/item
	icon = 'tiles.dmi'
	icon_state = "mob"
	density = 1
	var/atom/hit

/obj/item/Bump(atom/A)
	hit = A

// tg's thrownthing: step = get_step(AM, get_dir(AM, target_turf)), with the world step
/mob/verb/throw_at(sx as num, sy as num, sz as num, tx as num, ty as num, tz as num)
	var/turf/tt = T(tx, ty, tz)
	var/obj/item/I = new(T(sx, sy, sz))
	for(var/i in 1 to 12)
		if(I.loc == tt)
			break
		var/turf/step = get_step_world(I, get_dir(I, tt))
		if(!step || !I.Move(step))
			break
	world.log << "throw hit=[I.hit ? I.hit.name : "none"] at=[at(I)]"
	del I

/mob/verb/chase(sx as num, sy as num, sz as num, tx as num, ty as num, tz as num, towards as num)
	var/mob/chaser/C = new(T(sx, sy, sz))
	var/mob/target/Q = new(T(tx, ty, tz))
	Q.name = "quarry"
	if(towards)
		walk_towards(C, Q, 1)
	else
		walk_to(C, Q, 0, 1)
	var/i = 0
	while(i++ < 40 && get_dist(C, Q) > 1)
		sleep(1)
	world.log << "chase at=[at(C)] dist=[get_dist(C, Q)] waits=[i]"
	walk(C, 0)
	del C
	del Q
