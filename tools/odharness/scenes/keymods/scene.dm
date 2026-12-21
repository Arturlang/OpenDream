// RW's movement keys: "Any" and "Any+UP" macros send KeyDown / KeyUp with the key name; the game keeps keys_held
// and binds "Ctrl" (turn only) and "CtrlShift" (no movement) as held keys, released by the key-up of that name.
// Log: events_<engine>.txt, one line per verb call.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = "7x7"
	maxx = 10
	maxy = 10
	maxz = 1
	mob = /mob/player

/mob/player/Login()
	..()
	loc = locate(5, 5, 1)
	fdel("events_[ENGINE].txt")
	text2file("ready", "events_[ENGINE].txt")

/client/verb/KeyDown(k as text)
	set instant = TRUE
	set hidden = TRUE
	text2file("down [k]", "events_[ENGINE].txt")

/client/verb/KeyUp(k as text)
	set instant = TRUE
	set hidden = TRUE
	text2file("up [k]", "events_[ENGINE].txt")
