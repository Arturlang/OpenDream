#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/floor/MouseMove(location, control, params)
	note("MouseMove [x],[y] [params2list(params)["screen-loc"]]")

/obj/box
	icon = 'tiles.dmi'
	icon_state = "white"

/mob
	icon = 'tiles.dmi'
	icon_state = "white"

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	for(var/i in 2 to 8)
		new /obj/box(locate(i, 3, 1))
	fdel("events_[ENGINE].txt")
	winset(src, null, "map.focus=true")
	note("ready")

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/where(atom/A)
	return A ? "[A.x],[A.y]" : "null"

/atom/MouseEntered(location, control, params)
	note("MouseEntered [where(src)] [type]")

/atom/MouseExited(location, control, params)
	note("MouseExited [where(src)] [type]")

/client/MouseDown(atom/object, location, control, params)
	note("MouseDown [where(object)]")
	return ..()

/client/MouseUp(atom/object, location, control, params)
	note("MouseUp [where(object)]")
	return ..()

/client/MouseDrag(atom/src_object, over_object, src_location, over_location, src_control, over_control, params)
	note("MouseDrag [where(src_object)] [where(over_object)] [params2list(params)["screen-loc"]]")
	return ..()

/client/MouseDrop(atom/src_object, over_object, src_location, over_location, src_control, over_control, params)
	note("MouseDrop [where(src_object)] [where(over_object)]")
	return ..()

/client/Click(atom/object, location, control, params)
	note("Click [where(object)] [params2list(params)["screen-loc"]]")
	return ..()

// tg and TGMC walk from keyDown/keyUp verbs and a server key loop: one verb a press, one a release
/client/verb/keyDown(_key as text)
	set instant = TRUE
	set hidden = TRUE
	note("keyDown [_key]")

/client/verb/keyUp(_key as text)
	set instant = TRUE
	set hidden = TRUE
	note("keyUp [_key]")

/client/verb/setfps(n as num)
	set hidden = TRUE
	world.fps = n
	note("fps [world.fps]")

// For a hand-made BYOND reference: mark before and after moving the mouse; the lines between give the rate
/client/verb/mark()
	note("mark [world.time] [world.timeofday]")

// The same from a world topic (?mark, ?setfps=40): a recording script runs them with no typing
/world/Topic(T)
	var/list/q = params2list(T)
	if("mark" in q)
		note("mark [world.time] [world.timeofday]")
	if(q["setfps"])
		world.fps = text2num(q["setfps"])
		note("fps [world.fps]")
	return "ok"
