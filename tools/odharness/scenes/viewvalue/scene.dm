// RW reads client.view back after change_view("15x15") (getviewsize). Each value set to client.view and read back,
// world.view (a text "15x15" at compile time) and the range of view(). Log: events_<engine>.txt, "done" at the end.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = "15x15"
	maxx = 20
	maxy = 20
	maxz = 1
	mob = /mob/player

/proc/show(v)
	return "[isnum(v) ? "num" : (istext(v) ? "text" : "other")] [v]"

/proc/note(t)
	text2file(t, "events_[ENGINE].txt")

/mob/player/Login()
	..()
	loc = locate(10, 10, 1)
	fdel("events_[ENGINE].txt")
	note("world [show(world.view)]")
	note("client start [show(client.view)]")
	var/list/sets = list("15x15", 7, "7", "17x15", "13x13", 0, "1x1", 15, null, "15X15", " 15x15")
	for(var/v in sets)
		try
			client.view = v
			note("set [show(v)] -> [show(client.view)] range [length(range(client.view, src))]")
		catch(var/exception/e)
			note("set [show(v)] -> error [e.name] now [show(client.view)]")
	note("done")
