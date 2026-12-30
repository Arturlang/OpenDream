// RW preloads its ambience with load_resource() when you join. Only the lobby music should play.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/viewer

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/viewer
	icon = 'ghost.dmi'
	icon_state = "ghost"

/mob/viewer/Login()
	..()
	loc = locate(5, 5, 1)
	for(var/path in flist("ambience/"))
		client << load_resource("ambience/[path]", 0)
	src << load_resource('ambience/amb1.wav', 'ambience/amb2.wav', 10, 'tiles.dmi', -1)
	src << sound('lobby.wav', repeat = 1, wait = 0, volume = 50, channel = 1015)

// Preloaded files should still play with sound()
/mob/viewer/verb/ambience()
	set hidden = TRUE
	src << sound('ambience/amb1.wav', channel = 7, volume = 50)
