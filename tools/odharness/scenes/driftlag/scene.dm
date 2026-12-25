// Drift bodies on a server with slow ticks (time dilation): the drawn place must never step back. fps 20 as /tg/.
// Every row moves east (the last one north-east too), stops, goes on, and is put back at its start.
// Verb load MIN MAX: each tick is busy till world.tick_usage is between MIN and MAX (0 0: off). 167 is 40 % dilation.

/world
	view = 14
	maxx = 30
	maxy = 24
	maxz = 1
	fps = 20
	mob = /mob/watcher

/turf
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/wall
	density = 1
	icon_state = null

/obj/walker
	icon = 'tiles.dmi'
	icon_state = "bullet"
	density = 1
	var/stop_at = 0

/// The game stops it in its step into a tile, as /tg/ does with something to hold there
/obj/walker/od_drift_step(turf/T, Dir)
	. = ..()
	if(stop_at && x >= stop_at)
		stop_at = 0
		od_drift_stop(src)

/mob/watcher
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/watcher/verb/setfps(n as num)
	client.fps = n

var/load_min = 0
var/load_max = 0

/mob/watcher/verb/load(least as num, most as num)
	load_min = least
	load_max = most

/proc/loader()
	set waitfor = 0
	while(1)
		sleep(world.tick_lag)
		if(load_max)
			var/until = rand(load_min, load_max)
			while(world.tick_usage < until)
				continue

/obj/walker/proc/back(x, y)
	sleep(world.tick_lag * 8)
	od_drift_stop(src)
	loc = locate(x, y, 1)
	sleep(world.tick_lag * 6)

/// A zero-g walk: it eases up to its speed in 3 ds, a velocity each tick, then the key is let go
/obj/walker/proc/walk_for(ticks, speed)
	var/v = 0
	for(var/i in 1 to ticks)
		v = min(speed, v + speed / 6)
		od_drift(src, v, 0)
		sleep(world.tick_lag)

/proc/row_drift(y, speed)
	set waitfor = 0
	var/obj/walker/M = new(locate(2, y, 1))
	while(1)
		for(var/ticks in list(9, 14, 20))
			od_drift(M, speed, 0)
			sleep(world.tick_lag * ticks)
			od_drift_stop(M)
			sleep(world.tick_lag * 6)
		M.back(2, y)

/proc/row_walk(y)
	set waitfor = 0
	var/obj/walker/M = new(locate(2, y, 1))
	while(1)
		for(var/ticks in list(3, 8, 13, 20))
			M.walk_for(ticks, 6.67)
			od_drift_stop(M)
			sleep(world.tick_lag * 6)
		M.back(2, y)

/// A walk let go into a slower drift, then stopped
/proc/row_letgo(y)
	set waitfor = 0
	var/obj/walker/M = new(locate(2, y, 1))
	while(1)
		for(var/ticks in list(8, 13))
			M.walk_for(ticks, 6.67)
			od_drift(M, 2, 0)
			sleep(world.tick_lag * (ticks + 3))
			od_drift_stop(M)
			sleep(world.tick_lag * 6)
		M.back(2, y)

/proc/row_step(y, speed)
	set waitfor = 0
	var/obj/walker/M = new(locate(2, y, 1))
	while(1)
		for(var/i in 1 to 3)
			M.stop_at = M.x + 5
			od_drift(M, speed, 0)
			sleep(world.tick_lag * (round(120 / speed) + 6))
		M.back(2, y)

/proc/row_wall(y)
	set waitfor = 0
	var/obj/walker/M = new(locate(2, y, 1))
	new /turf/wall(locate(16, y, 1))
	while(1)
		M.walk_for(50, 6.67)
		M.back(2, y)

/// Tile steps with a drift from the last one, as a push-off
/proc/row_push(y)
	set waitfor = 0
	var/obj/walker/M = new(locate(2, y, 1))
	while(1)
		for(var/i in 1 to 3)
			M.glide_size = 32 / 3
			step(M, EAST)
			od_drift(M, 2, 0)
			sleep(world.tick_lag * (8 + i * 3))
			od_drift_stop(M)
			sleep(world.tick_lag * 6)
		M.back(2, y)

/// North-east up to a wall row, then along it
/proc/row_slide(y)
	set waitfor = 0
	var/obj/walker/M = new(locate(2, y, 1))
	for(var/x in 1 to 30)
		new /turf/wall(locate(x, y + 3, 1))
	while(1)
		for(var/i in 1 to 40)
			var/list/info = od_drift_info(M)
			var/gap = y + 2 - (M.y + (info ? info[4] : 0))
			var/vy = min(4.7, gap * 10 / world.tick_lag)
			od_drift(M, sqrt(6.67 ** 2 - vy ** 2), vy)
			sleep(world.tick_lag)
		od_drift_stop(M)
		M.back(2, y)

/world/New()
	..()
	row_drift(2, 2)
	row_walk(4)
	row_letgo(6)
	row_step(8, 6)
	row_step(10, 20)
	row_wall(12)
	row_push(14)
	row_slide(18)
	loader()

/mob/watcher/Login()
	..()
	loc = locate(15, 15, 1)
