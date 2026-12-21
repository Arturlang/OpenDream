// MOVE-67, the user: "pixel movement can let you see black tiles". A mob at rest between tiles (od_drift Trail, as
// /tg/'s gravity pixel walk): its loc is the tile its centre is in, and the client must take sight from that tile, as
// the server's view() does. A wall row at y 8 with a gap at x 8; the player rests in the gap, off its centre.

/world
	view = 4
	maxx = 15
	maxy = 15
	maxz = 1
	fps = 20
	mob = /mob/rester

/turf
	icon = 'tiles.dmi'
	icon_state = "white"

/turf/w
	icon_state = "black"
	density = 1
	opacity = 1

/world/New()
	..()
	for(var/x in 1 to 15)
		if(x != 8)
			new /turf/w(locate(x, 8, 1))
	for(var/turf/T in world)
		T.name = "h[T.x]_[T.y]"

/proc/turf_names(list/L)
	var/list/out = list()
	for(var/turf/T in L)
		out += T.name
	return out.len ? jointext(out, ",") : "-"

/mob/rester
	icon = 'tiles.dmi'
	icon_state = "white"

/mob/rester/Login()
	..()
	loc = locate(8, 8, 1)

/mob/verb/tiles()
	world.log << "tiles view=[turf_names(view(src))] range=[turf_names(range(src))] at=[x],[y]"

/// Back to the gap's centre (through a far tile: a step of one tile would glide)
/mob/verb/home()
	od_drift_stop(src, 0, 1)
	loc = locate(2, 2, 1)
	sleep(world.tick_lag)
	loc = locate(8, 8, 1)

/// Walks at vy tiles a second (no momentum) for the ticks given, then stops where it is
/mob/verb/rest(vy as num, ticks as num)
	od_drift(src, 0, vy, 1)
	sleep(world.tick_lag * ticks)
	od_drift_stop(src, 0, 1)
	var/list/i = od_drift_info(src)
	world.log << "rested at=[x],[y] offset=[i ? i[4] : 0]"
