// In-game bug report (.bugreport, Ctrl+Shift+F12, the OpenDream menu): a map with a plane master, screen objects,
// TGMC-style Any macros, an output control. Verbs for the test: a .bugreport sent by the server (must be refused)
// and a game macro on Ctrl+Shift+F12 (the game's key wins).
// Log: events_<engine>.txt
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	name = "Bug Report Scene: café & #1"
	view = 7
	maxx = 15
	maxy = 15
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/walker

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/walker
	icon = 'tiles.dmi'
	icon_state = "white"

/atom/movable/screen
	icon = 'tiles.dmi'
	icon_state = "white"
	screen_loc = "1,1"

/atom/movable/screen/plane_master
	name = "game plane master"
	appearance_flags = PLANE_MASTER
	plane = 0
	screen_loc = "CENTER"
	blend_mode = BLEND_OVERLAY

/client/verb/keyDown(_key as text)
	set instant = TRUE
	set hidden = TRUE
	note("down [_key]")

/client/verb/keyUp(_key as text)
	set instant = TRUE
	set hidden = TRUE
	note("up [_key]")

// The server asks the client for a bug report: the client must refuse it
/client/verb/server_bugreport()
	set hidden = TRUE
	winset(src, null, "command=.bugreport server-sent")
	note("server sent .bugreport")

// The game binds Ctrl+Shift+F12 itself
/client/verb/bind_bugkey()
	set hidden = TRUE
	winset(src, "default-bugkey", "parent=default;name=Ctrl+Shift+F12;command=game-bugkey")
	note("bound Ctrl+Shift+F12")

/client/verb/game_bugkey()
	set hidden = TRUE
	note("game macro Ctrl+Shift+F12")

/mob/walker/Login()
	..()
	fdel("events_[ENGINE].txt")
	loc = locate(5, 8, 1)
	var/atom/movable/screen/s = new
	s.name = "hud button"
	client.screen += s
	client.screen += new /atom/movable/screen/plane_master
	src << "Welcome to the bug report scene."
	note("login")
