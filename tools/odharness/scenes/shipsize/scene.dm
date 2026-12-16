// PERF-21 (OD only, measure): cost of a flying ship by its size. A 300x300 host of space with a station block (walls
// round, floor inside) at 30..120, 30..270. Verbs (all results go to shipsize_out.txt, one line each):
//  make(w, h): the ships are taken away and one w x h ship is built at 140,40 (walls round, floor inside; a lamp each
//    5 tiles, a dense crate each 20, an item each 8, a mob each 50 tiles), made a docked od_grid, memory noted.
//  fleet(n, w, h): n ships of w x h in a row, 3 tiles apart.
//  undock_t(), dock_t(): each ship undocks / docks (forced, where it sits) with the part times and the next ticks.
//  fly(case, secs): the ships move for secs and the tick times are noted. case: rest (docked), off (2 tiles/s in open
//    space), near (2 tiles/s along the station's east wall, 1 tile off), turn (20 degrees/s), walk (off, with the
//    mobs on board stepping each tick).
//  eye(where): 1 the viewer on board the first ship, 0 on the host 4 tiles west of the ship's west wall, far: 250,280.
//  inrange(): the first ship placed from far (250 tiles off) to just east of the viewer on the host.
//  rays(on): the SS14 vision mode.

#define LIGHTING_PLANE 10

/world
	maxx = 300
	maxy = 300
	maxz = 1
	fps = 20
	view = "19x15"
	turf = /turf/space
	mob = /mob/viewer

/turf/space
	icon = 'light.dmi'
	icon_state = "floor"
	color = "#101018"

/turf/station
	icon = 'light.dmi'
	icon_state = "floor"
	color = "#808090"

/turf/station/wall
	icon_state = "wall"
	density = 1
	opacity = 1

/turf/ship
	icon = 'light.dmi'
	icon_state = "floor"
	color = "#90A0B0"

/turf/ship/wall
	icon_state = "wall"
	density = 1
	opacity = 1

/obj/lamp
	icon = 'light.dmi'
	icon_state = "floor"
	color = "#FFFF80"
	transform = matrix(0.3, 0, 0, 0, 0.3, 0)
	anchored = 1

/obj/crate
	icon = 'light.dmi'
	icon_state = "wall"
	color = "#A06030"
	transform = matrix(0.6, 0, 0, 0, 0.6, 0)
	density = 1
	anchored = 1

/obj/item
	icon = 'light.dmi'
	icon_state = "floor"
	color = "#30C030"
	transform = matrix(0.4, 0, 0, 0, 0.4, 0)

/mob/npc
	icon = 'light.dmi'
	icon_state = "wall"
	color = "#C03030"
	transform = matrix(0.5, 0, 0, 0, 0.5, 0)

/mob/viewer
	icon = 'light.dmi'
	icon_state = "wall"
	color = "#FFFFFF"
	transform = matrix(0.5, 0, 0, 0, 0.5, 0)

/atom/movable/screen
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"

/atom/movable/screen/lighting
	plane = LIGHTING_PLANE
	blend_mode = BLEND_MULTIPLY

var/list/ships = list()
/// Per ship: list(corner turf, w, h, port turf (west wall middle), mobs)
var/list/ship_info = list()
var/walking = 0

/world/New()
	..()
	for(var/turf/T in block(locate(30, 30, 1), locate(120, 270, 1)))
		if(T.x == 30 || T.x == 120 || T.y == 30 || T.y == 270)
			new /turf/station/wall(T)
		else
			new /turf/station(T)
	od_light_plane(LIGHTING_PLANE, 0.01)
	od_light_plane(LIGHTING_PLANE, 0, 0, null, 1)
	out("start")

/proc/out(text)
	text2file("[world.time] [text]\n", "shipsize_out.txt")

/mob/viewer/Login()
	..()
	client.screen += new /atom/movable/screen/lighting
	loc = locate(125, 150, 1)

/proc/clear_ships()
	walking = 0
	for(var/datum/od_grid/G in ships)
		if(!G.docked)
			G.set_velocity(0, 0, 0)
			var/list/info = ship_info[G]
			G.dock(info[4], WEST, locate(G.get_host_turf(info[4]).x - 1, G.get_host_turf(info[4]).y, 1), EAST, 1)
	for(var/datum/od_grid/G in ships)
		var/list/info = ship_info[G]
		for(var/turf/T in G.turfs)
			for(var/atom/movable/A in T)
				if(!istype(A, /mob/viewer))
					del(A)
			new /turf/space(T)
		G.release()
	ships.Cut()
	ship_info.Cut()
	var/mob/viewer/V = locate() in world
	if(V)
		V.loc = locate(125, 150, 1)

/proc/build_ship(x0, y0, w, h)
	var/list/mobs = list()
	var/n = 0
	for(var/turf/T in block(locate(x0, y0, 1), locate(x0 + w - 1, y0 + h - 1, 1)))
		if(T.x == x0 || T.x == x0 + w - 1 || T.y == y0 || T.y == y0 + h - 1)
			new /turf/ship/wall(T)
			continue
		new /turf/ship(T)
		n++
		var/i = (T.x - x0) + (T.y - y0) * w
		if((T.x - x0) % 5 == 2 && (T.y - y0) % 5 == 2)
			var/obj/lamp/L = new(T)
			od_set_light(L, 5, 1, "#FFFFFF")
		else if(i % 20 == 7)
			new /obj/crate(T)
		else if(i % 8 == 3)
			new /obj/item(T)
		else if(i % 50 == 11)
			mobs += new /mob/npc(T)
	var/turf/port = locate(x0, y0 + round(h / 2), 1)
	new /turf/ship(port)
	var/turf/centre = locate(x0 + round(w / 2), y0 + round(h / 2), 1)
	for(var/atom/movable/A in centre)
		del(A)
	for(var/turf/T in block(locate(x0, y0, 1), locate(x0 + w - 1, y0 + h - 1, 1)))
		od_light_tile(T, TRUE)
	var/datum/od_grid/G = new /datum/od_grid(locate(x0, y0, 1), locate(x0 + w - 1, y0 + h - 1, 1))
	ships += G
	ship_info[G] = list(locate(x0, y0, 1), w, h, port, mobs, centre)
	return G

/// Column and row of ship i (1 based) of w x h ships laid from x0 to x 295
/proc/slot_of(i, w, h, x0)
	var/cols = max(1, round((295 - x0) / (w + 3)))
	return list(x0 + ((i - 1) % cols) * (w + 3), 40 + round((i - 1) / cols) * (h + 3))

/mob/verb/make(w as num, h as num)
	fleet(1, w, h)

/mob/verb/fleet(n as num, w as num, h as num)
	clear_ships()
	var/heap0 = __od_gc_heap()
	var/t0 = world.timeofday
	for(var/i in 1 to n)
		var/list/at = slot_of(i, w, h, 140)
		build_ship(at[1], at[2], w, h)
	var/heap1 = __od_gc_heap()
	var/G = ships[1]
	var/list/info = ship_info[G]
	out("made n [n] w [w] h [h] tiles [w * h] mobs [length(info[5])] heap_kib [round(heap1 - heap0)] build_ds [world.timeofday - t0]")

/proc/stats_line(label, list/s)
	out("[label] parts [jointext(s["parts"], ";")]")
	out("[label] ticks [jointext(s["ticks"], ";")]")

/mob/verb/undock_t()
	__od_grid_stats("on")
	var/u0 = world.tick_usage
	for(var/datum/od_grid/G in ships)
		G.undock()
	var/du = world.tick_usage - u0
	sleep(10)
	stats_line("undock usage [du]", __od_grid_stats("get"))
	__od_grid_stats("off")

/mob/verb/dock_t()
	for(var/datum/od_grid/G in ships)
		G.set_velocity(0, 0, 0)
	sleep(2)
	__od_grid_stats("on")
	var/u0 = world.tick_usage
	for(var/datum/od_grid/G in ships)
		var/list/info = ship_info[G]
		var/turf/p = G.get_host_turf(info[4])
		G.dock(info[4], WEST, locate(p.x - 1, p.y, 1), EAST, 1)
	var/du = world.tick_usage - u0
	sleep(10)
	stats_line("dock usage [du]", __od_grid_stats("get"))
	__od_grid_stats("off")

/// Places each ship (undocked) for a case, laid out from x0 (the first column's west wall)
/proc/place_ships(x0, dy)
	var/i = 0
	for(var/datum/od_grid/G in ships)
		i++
		var/list/info = ship_info[G]
		var/w = info[2]
		var/h = info[3]
		var/list/at = slot_of(i, w, h, x0)
		G.set_velocity(0, 0, 0)
		G.place(at[1] + (w - 1) / 2, at[2] + dy + (h - 1) / 2, 0)

/mob/verb/fly(what as text, secs as num)
	if(what != "rest")
		for(var/datum/od_grid/G in ships)
			if(G.docked)
				G.undock()
		if(what == "near")
			place_ships(122, 0)
		else if(what == "turn" && length(ships) == 1)
			// Room for the corners to swing: the centre 75 tiles from the station's wall and from the map's edges
			var/datum/od_grid/G1 = ships[1]
			var/list/i1 = ship_info[G1]
			G1.set_velocity(0, 0, 0)
			G1.place(max(195, 140 + (i1[2] - 1) / 2), 150, 0)
		else
			place_ships(140, 0)
	sleep(5)
	for(var/datum/od_grid/G in ships)
		if(what == "turn")
			G.set_velocity(0, 0, 20)
		else if(what != "rest")
			G.set_velocity(0, 2, 0)
	if(what == "walk")
		start_walkers()
	sleep(5)
	__od_grid_stats("on")
	sleep(secs * 10)
	var/list/s = __od_grid_stats("get")
	__od_grid_stats("off")
	walking = 0
	for(var/datum/od_grid/G in ships)
		G.set_velocity(0, 0, 0)
	stats_line("fly [what] secs [secs]", s)

/proc/start_walkers()
	walking++
	var/me = walking
	spawn(0)
		while(walking == me)
			for(var/datum/od_grid/G in ships)
				var/list/info = ship_info[G]
				for(var/mob/npc/M in info[5])
					step_rand(M)
			sleep(1)

/mob/verb/eye(where as num)
	var/mob/viewer/V = locate() in world
	var/datum/od_grid/G = length(ships) ? ships[1] : null
	if(where == 1 && G)
		var/list/info = ship_info[G]
		V.loc = info[6]
	else if(where == 0 && G)
		var/list/info = ship_info[G]
		var/turf/p = G.get_host_turf(info[4]) || info[4]
		V.loc = locate(max(1, p.x - 4), p.y, 1)
	else
		V.loc = locate(250, 280, 1)
	out("eye [where] at [V.x],[V.y],[V.z]")

/// The viewer far off (10,10), then on the host 4 tiles west of the first ship's port: the ship comes into range
/mob/verb/inrange()
	var/datum/od_grid/G = ships[1]
	var/list/info = ship_info[G]
	var/mob/viewer/V = locate() in world
	V.loc = locate(10, 10, 1)
	sleep(30)
	__od_grid_stats("on")
	var/turf/p = G.get_host_turf(info[4]) || info[4]
	V.loc = locate(max(1, p.x - 4), p.y, 1)
	sleep(20)
	stats_line("inrange", __od_grid_stats("get"))
	__od_grid_stats("off")

/mob/verb/setfps(n as num)
	client.fps = n
	out("fps [client.fps]")

/mob/verb/rays(on as num)
	od_sight_rays(on)
