// Walk glides through a busy server tick (a /tg/ server: ticks of 100-300 ms a few times a minute). fps 20.
// The client's mob (the eye) and four other mobs walk east from x 2 to x 26, then are put back at x 2. Rows (y):
//   y 4: a step each 2 ticks, glide_size 16       y 6: 3 ticks, glide_size 32 / 3 (/tg/ walk)
//   y 8: the eye, 3 ticks, glide_size 32 / 3      y 10: 4 ticks, glide_size 8      y 12: each tick, glide_size 32
// Verb hitches ON MS: the server is busy MS ms each 0.75 s, then runs the late ticks back to back.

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

/mob/npc
	icon = 'tiles.dmi'
	icon_state = "bullet"

/mob/watcher
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/watcher/verb/setfps(n as num)
	client.fps = n

var/hitching = 0

/mob/watcher/verb/hitches(on as num, ms as num)
	set waitfor = 0
	hitching = on
	while(hitching)
		sleep(world.tick_lag * 15)
		var/start = world.timeofday
		while(hitching && world.timeofday - start < (ms || 200) / 100)
			continue

/proc/walker(atom/movable/M, y, delay)
	set waitfor = 0
	while(M)
		M.loc = locate(2, y, 1)
		sleep(world.tick_lag * 6)
		M.glide_size = 32 / delay
		while(M.x < 26)
			step(M, EAST)
			sleep(world.tick_lag * delay)
		sleep(world.tick_lag * 4)

/world/New()
	..()
	walker(new /mob/npc, 4, 2)
	walker(new /mob/npc, 6, 3)
	walker(new /mob/npc, 10, 4)
	walker(new /mob/npc, 12, 1)

/mob/watcher/Login()
	..()
	walker(src, 8, 3)
