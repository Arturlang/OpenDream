// PERF-44 c: new big icon files arriving at once (a /tg/ blast's first frame: 30-50 ms on the main thread). Four icon
// files of one 2048x2048 state each, used by nothing until the verb bigicons makes an obj of each in view in one tick.
// Logs "BIGICONS made" when done.
/world
	view = 5
	maxx = 11
	maxy = 11
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/player
	icon = null

/mob/player/Login()
	..()
	loc = locate(6, 6, 1)
	world.log << "BIGICONS ready"

/obj/big
	icon_state = "s0"
	transform = matrix(0.03, 0, 0, 0, 0.03, 0)

/mob/verb/bigicons()
	set hidden = 1
	var/list/files = list('big0.dmi', 'big1.dmi', 'big2.dmi', 'big3.dmi')
	var/i = 0
	for(var/f in files)
		var/obj/big/B = new(locate(4 + i, 6, 1))
		B.icon = f
		i++
	world.log << "BIGICONS made"
