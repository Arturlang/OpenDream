// PHYS-2: stepping off a floor into a drift between tiles (od_drift), and the drift's end at a wall. fps 20 as /tg/.
// Rows (y): a walker steps east every DELAY ticks (glide_size 32 / DELAY) on the floor (x 1-10); its step onto space
// (x 11) starts a drift east at a tg force's speed in the same tick (as tg's Moved() -> newtonian_move); a wall (x 16,
// 16, 22, 28) stops it a tile before (od_drift_step -> Move fails). Then it is put back at x 2. Speeds: tg 10 / delay tiles a second,
// delay = 5 / (0.625 + 0.375 * force) ds: force 1 = 2, 5 = 5, 25 = 20.
//   y 3: walk 4 ticks, force 1    y 5: run 2 ticks, force 1    y 7: walk 4, force 5    y 9: walk 4, force 25
//   y 11, 13: plain walks (4 and 2 ticks) along the floor row the whole way (the reference: no drift)
// The client's mob stands at 15,8. Verb setfps N: client.fps.

/world
	view = 14
	maxx = 30
	maxy = 16
	maxz = 1
	fps = 20
	mob = /mob/watcher

/turf
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/space
	icon = null

/turf/wall
	density = 1

/obj/walker
	icon = 'tiles.dmi'
	icon_state = "bullet"
	density = 1

/mob/watcher
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/watcher/verb/setfps(n as num)
	client.fps = n

var/hitching = 0

/// Verb hitches 1 MS: the server is busy MS ms each 0.75 s (a loaded PC: then it runs the late ticks back to back)
/mob/watcher/verb/hitches(on as num, ms as num)
	set waitfor = 0
	hitching = on
	while(hitching)
		sleep(world.tick_lag * 15)
		var/start = world.timeofday
		while(hitching && world.timeofday - start < (ms || 200) / 100)
			continue

/// Makes the f5 walk drift 17 tiles instead of 10, to catch bodies that slowly fall behind a busy server
/mob/watcher/verb/farwall()
	new /turf/space(locate(22, 7, 1))
	new /turf/wall(locate(29, 7, 1))

/proc/tg_speed(force)
	return 10 / (5 / (0.625 + 0.375 * force))

/proc/walker(y, delay, force)
	set waitfor = 0
	var/obj/walker/M = new(locate(2, y, 1))
	while(M)
		M.loc = locate(2, y, 1)
		sleep(world.tick_lag * 6)
		M.glide_size = 32 / delay
		while(M.x < (force ? 11 : 26))
			step(M, EAST)
			if(force && M.x >= 11)
				od_drift(M, tg_speed(force), 0)
				break
			sleep(world.tick_lag * delay)
		while(od_drift_info(M))
			sleep(world.tick_lag)
		world.log << "DRIFTEND [y] [M.x]"
		sleep(world.tick_lag * 6)

/// PHYS-3: a walk with no momentum (od_drift Trail, drawn behind the server) at 10 t/s along y, a stop at once at x 9
/// (od_drift_stop Now), on after 5 ticks, a stop at once at x 20
/proc/trail_walker(y)
	set waitfor = 0
	var/obj/walker/M = new(locate(2, y, 1))
	while(M)
		M.loc = locate(2, y, 1)
		sleep(world.tick_lag * 6)
		od_drift(M, 10, 0, 1)
		while(M.x < 9)
			sleep(world.tick_lag)
		od_drift_stop(M, 0, 1)
		sleep(world.tick_lag * 5)
		od_drift(M, 10, 0, 1)
		while(M.x < 20)
			sleep(world.tick_lag)
		od_drift_stop(M, 0, 1)
		// A rest between tiles keeps od_drift_info: no wait on it
		sleep(world.tick_lag * 8)

/world/New()
	..()
	for(var/turf/T in block(locate(11, 1, 1), locate(30, 10, 1)))
		new /turf/space(T)
	// Walls near enough that each cycle is under 5 s
	new /turf/wall(locate(16, 3, 1))
	new /turf/wall(locate(16, 5, 1))
	new /turf/wall(locate(22, 7, 1))
	new /turf/wall(locate(28, 9, 1))
	walker(3, 4, 1)
	walker(5, 2, 1)
	walker(7, 4, 5)
	walker(9, 4, 25)
	walker(11, 4, 0)
	walker(13, 2, 0)
	trail_walker(15)

/mob/watcher/Login()
	..()
	loc = locate(15, 8, 1)
