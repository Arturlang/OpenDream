// MOVE-27: the client's mob (the eye) walks as /tg/'s client/Move does at run pace (move delay 3 ticks, glide_size
// 32 / 3): a straight step each 3 ticks; a diagonal step two straight moves in one tick (/tg/'s Move splits it) each
// 4 ticks (delay * 1.41 floored to a tick), glide_size 32 / 4. The keys switch between straight and diagonal:
// east, north-east, east, south-east, north, north-east, east, ... Holds of 2-4 steps, then it is put back.
// fps 20 as /tg/.

/world
	view = 14
	maxx = 40
	maxy = 30
	maxz = 1
	fps = 20
	mob = /mob/watcher

/turf
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/watcher
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/watcher/verb/setfps(n as num)
	client.fps = n

/// One /tg/ key step: glide_size from the delay, a diagonal as two straight moves in the same tick
/mob/watcher/proc/tg_step(dir)
	var/diagonal = dir & (dir - 1)
	var/delay = diagonal ? 4 : 3
	glide_size = 32 / delay
	if(diagonal)
		step(src, dir & (NORTH|SOUTH))
		step(src, dir & (EAST|WEST))
	else
		step(src, dir)
	return delay

/mob/watcher/proc/walk_loop()
	set waitfor = 0
	var/list/keys = list(EAST, NORTHEAST, EAST, SOUTHEAST, NORTH, NORTHEAST, EAST, SOUTHEAST, SOUTH, SOUTHEAST, EAST, NORTHEAST)
	var/list/counts = list(3, 2, 2, 3, 2, 3, 2, 2, 2, 3, 2, 2)
	while(src)
		loc = locate(3, 15, 1)
		sleep(world.tick_lag * 6)
		for(var/i in 1 to length(keys))
			for(var/k in 1 to counts[i])
				sleep(world.tick_lag * tg_step(keys[i]))
		sleep(world.tick_lag * 4)

/mob/watcher/Login()
	..()
	walk_loop()
