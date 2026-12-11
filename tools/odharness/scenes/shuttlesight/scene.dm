// SHUTTLE-7 (OD only): sight across a flying ship's hull. Station walls hide what is behind them from on board, the
// ship's hull hides its inside from the station, and view() / hearers() on the server give the same as the client draws.
// Station: floor x 5-15, y 14-26; an opaque wall column at x 13 with an open gap at 13,23. Ship: turfs 20,17 to 26,23
// of level 1 made a /datum/od_grid and flown (ship_z 2): walls round, an open hole in the west wall at 20,20, a shut
// opaque airlock at 26,20. Pivot (23,20); place(19, 20, 0) puts the hole at host 16,20.
// Targets (mobs, named): "front" at 15,20 (between the hole and the wall), "behind" at 10,20 (behind the wall),
// "gap" at 10,23 (behind the gap), "near" at 12,20 (just behind the wall), "aboard" at ship 24,21.
// Verbs: put x y z, pose x y angle, motion vx vy w (SHUTTLE-19), seen (world.log "seen view=... oview=... hearers=... viewers=... range=...").
// PERF-11 B: turfs are named h<x>_<y> (host) and s<x>_<y> (ship); verbs tiles (world.log "tiles view=... range=..."),
// rays on (od_sight_rays).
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
	layer = 5

/mob/target
	icon = 'tiles.dmi'
	icon_state = "bystander"
	layer = 4

var/datum/od_grid/ship
var/mob/walker/walker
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
	target("gap", 10, 23)
	target("near", 12, 20)

/proc/target(name, x, y)
	var/mob/target/M = new(locate(x, y, 1))
	M.name = name
	targets += M

/world/New()
	..()
	build()
	// PERF-11 B: each turf named by its place (the ship's by its own tile), so the client's drawn turfs can be listed
	for(var/turf/T in world)
		T.name = "[T.z == 1 ? "h" : "s"][T.x]_[T.y]"

/proc/turf_names(list/L)
	var/list/out = list()
	for(var/turf/T in L)
		out += T.name
	return out.len ? jointext(out, ",") : "-"

// PERF-11 B: the turfs in view() and in range() of the player (world.log "tiles view=... range=...")
/mob/verb/tiles()
	// Host turfs under the hull: in range(), never in view() (covered); the client keeps them under the ship's sprites
	var/list/covered = list()
	for(var/turf/T in range(src))
		if(T.z == 1 && ship.get_ship_turf(T))
			covered += T
	world.log << "tiles view=[turf_names(view(src))] range=[turf_names(range(src))] covered=[turf_names(covered)] at=[x],[y],[z]"

// PERF-11 B: the SS14 vision mode on (1) or off (0)
/mob/verb/rays(on as num)
	od_sight_rays(on)
	world.log << "rays [on]"

/mob/walker/Login()
	..()
	walker = src
	loc = locate(21, 20, ship.ship_z)

// Each player may pick the rule their own picture is drawn by (1), or all follow the server's rule (0)
/mob/verb/choice(on as num)
	od_sight_picture_choice(on)
	world.log << "choice [on]"

/mob/verb/put(x as num, y as num, z as num)
	loc = locate(x, y, z)
	world.log << "put [src.x] [src.y] [src.z]"

/mob/verb/pose(x as num, y as num, a as num)
	ship.set_input()
	ship.place(x, y, a)
	world.log << "pose [ship.x] [ship.y] [ship.angle] [ship.ship_z]"

// The ship's velocity and turn; 0 0 0 stops it
/mob/verb/motion(vx as num, vy as num, w as num)
	ship.set_velocity(vx, vy, w)
	world.log << "motion [vx] [vy] [w]"

/proc/names(list/L)
	var/list/out = list()
	for(var/mob/target/M in L)
		out += M.name
	return out.len ? jointext(sortList(out), ",") : "-"

/proc/sortList(list/L)
	var/list/out = L.Copy()
	for(var/i in 1 to out.len)
		for(var/j in 1 to out.len - i)
			if(sorttext(out[j], out[j + 1]) < 0)
				out.Swap(j, j + 1)
	return out

// Sight films: for n ticks the turfs in view() and range() of the player and of the watcher, each tick
// (world.log "tl <time> view=... range=... wview=... wrange=...")
/mob/watcher
	icon = 'tiles.dmi'
	icon_state = "bystander"
	name = "watcher"

var/mob/watcher/watcher

/mob/verb/watch(x as num, y as num)
	if(!watcher)
		watcher = new(locate(x, y, 1))
	watcher.loc = locate(x, y, 1)
	world.log << "watch [x] [y]"

/mob/verb/tilelog(n as num)
	set waitfor = FALSE
	world.log << "tilelog start [world.time]"
	for(var/i in 1 to n)
		var/w = watcher ? "wview=[turf_names(view(watcher))] wrange=[turf_names(range(watcher))]" : ""
		var/list/covered = list()
		for(var/turf/T in block(locate(1, 1, 1), locate(world.maxx, world.maxy, 1)))
			if(ship.get_ship_turf(T))
				covered += T
		world.log << "tl [world.time] view=[turf_names(view(src))] range=[turf_names(range(src))] covered=[turf_names(covered)] [w] at=[x],[y],[z] ship=[ship.x],[ship.y],[ship.angle]"
		sleep(world.tick_lag)
	world.log << "tilelog done [world.time]"

// n steps round the deck from where the player is (east 2, north 2, west 2, south 2), a step each delay ticks
/mob/verb/patrol(n as num, delay as num)
	set waitfor = FALSE
	var/list/dirs = list(4, 4, 1, 1, 8, 8, 2, 2)
	glide_size = 32 / delay
	for(var/i in 1 to n)
		step(src, dirs[(i - 1) % 8 + 1])
		sleep(world.tick_lag * delay)
	glide_size = 8
	world.log << "patrol done [x] [y] [z]"

/mob/verb/seen()
	var/list/inview = list()
	for(var/mob/target/M in targets)
		if(M in view(src))
			inview += M
	world.log << "seen view=[names(view(src))] oview=[names(oview(src))] hearers=[names(hearers(src))] viewers=[names(viewers(src))] range=[names(range(src))] in=[names(inview)] at=[x],[y],[z]"

// The cost of sight here: n calls of view() and of hearers(), ms a call (world.log "viewcost view=... hearers=...")
/mob/verb/viewcost(n as num)
	var/count = 0
	var/start = world.timeofday
	for(var/i in 1 to n)
		count += length(view(src))
	var/view_ms = (world.timeofday - start) * 100 / n
	start = world.timeofday
	for(var/i in 1 to n)
		count += length(hearers(src))
	var/hear_ms = (world.timeofday - start) * 100 / n
	world.log << "viewcost view=[view_ms] hearers=[hear_ms] count=[count]"
