// MOVE-28: a walk with no momentum (od_drift Trail, as /tg/'s gravity pixel walk) that stops between tiles; then
// something dense comes into the tile its edge is over (a mob, a crate). Rows (y): y 4 a dense obj comes beside it;
// y 8 a dense mob comes beside it; y 12 nothing comes (the reference). Each walker: from x 3 east at 6.67 tiles a
// second for 4 ticks (stops at 4.33), still 30 ticks (the obj comes 6 ticks after the stop), then put back. fps 20.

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

/obj/walker
	icon = 'tiles.dmi'
	icon_state = "bullet"
	density = 1

/obj/crate
	density = 1

/mob/blocker
	density = 1

/mob/watcher
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/watcher/verb/setfps(n as num)
	client.fps = n

/proc/rest_walker(y, atom/movable/comer)
	set waitfor = 0
	var/obj/walker/W = new(locate(3, y, 1))
	while(W)
		if(comer)
			comer.loc = locate(20, y, 1)
		// Through a far tile: a move of one tile back would be glided, not put back
		W.loc = locate(28, y, 1)
		sleep(world.tick_lag)
		W.loc = locate(3, y, 1)
		sleep(world.tick_lag * 6)
		od_drift(W, 20 / 3, 0, 1)
		sleep(world.tick_lag * 4)
		od_drift_stop(W, 0, 1)
		sleep(world.tick_lag * 6)
		if(comer)
			comer.loc = get_step(W, EAST)
		sleep(world.tick_lag * 24)

/world/New()
	..()
	rest_walker(4, new /obj/crate(locate(20, 4, 1)))
	rest_walker(8, new /mob/blocker(locate(20, 8, 1)))
	rest_walker(12, null)

/mob/watcher/Login()
	..()
	loc = locate(15, 8, 1)
