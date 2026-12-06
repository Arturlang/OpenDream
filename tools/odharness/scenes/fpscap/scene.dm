// Frame cap as BYOND: client.fps 0 draws at world.fps, client.tick_lag is 10 / client.fps (Goonstation sets only
// tick_lag). Verbs set them; each writes the pair to world.log as "FPSVARS fps=<fps> tick_lag=<tick_lag>".
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	world.log << "FPSVARS login fps=[client.fps] tick_lag=[client.tick_lag]"

/mob/verb/set_fps(n as num)
	client.fps = n
	world.log << "FPSVARS fps=[client.fps] tick_lag=[client.tick_lag]"

/mob/verb/set_tick_lag(n as num)
	client.tick_lag = n
	world.log << "FPSVARS fps=[client.fps] tick_lag=[client.tick_lag]"
