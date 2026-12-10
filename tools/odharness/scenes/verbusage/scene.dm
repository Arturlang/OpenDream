// world.tick_usage as player input sees it (TG-44). BYOND 516 reads 10-50 in verbs and Click() here (the place in the tick where the
// command came). /tg/ queues a click to the next MC run when it reads 95
// or more. Login runs verb tu 6 times through the client (winset command); a Click() from the test gives "click".
// A line: "<kind> <tick_usage rounded>". Log: events_<engine>.txt.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	fps = 20
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/player

/world/New()
	..()
	fdel("events_[ENGINE].txt")

/proc/note(text)
	text2file(text, "events_[ENGINE].txt")

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "white"

/turf/floor/Click()
	note("click [round(world.tick_usage)]")

/mob/player
	icon = 'tiles.dmi'
	icon_state = "white"
	color = "#ff0000"

/mob/player/Login()
	..()
	note("login")
	spawn(10)
		for(var/i in 1 to 6)
			winset(src, null, "command=tu")
			sleep(3)

/mob/player/verb/tu()
	note("verb [round(world.tick_usage)]")
