// PERF-12: a world with 90,000 appearances (a name per turf), as /tg/ has 75,000 at round start. The server sends
// a new client the table of all of them. Client case bigjoin reads the server's tick log for the cost of the join.
/world
	view = 7
	maxx = 300
	maxy = 300
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/world/New()
	..()
	for(var/turf/T in world)
		T.name = "t[T.x]_[T.y]"
	world.log << "BIGJOIN ready"

/mob/Login()
	..()
	loc = locate(150, 150, 1)
	world.log << "BIGJOIN login"
