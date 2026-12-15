// The client's OpenDream menu (MISC-48): the game gets and sets its entries by id (winget/winset), as a skin's.
// The main window's is-fullscreen (MISC-47): tg's Toggle Fullscreen and TGMC's.
// Log: events_<engine>.txt; winget results: results_<engine>.txt, "key<TAB>value" a line
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	name = "OpenDream Menu Scene"
	view = 5
	maxx = 11
	maxy = 11
	maxz = 1
	fps = 20

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/result(key, value)
	text2file("[key]\t[value]", "results_[ENGINE].txt")

/client/verb/noop()
	set hidden = TRUE

/client/verb/getmenu()
	set hidden = TRUE
	fdel("results_[ENGINE].txt")
	result("menus", winget(src, null, "menus"))
	result("list", winget(src, "menu.*", "name"))
	result("listhidden", winget(src, "opendream_menu.*", "name"))
	result("bugreport.name", winget(src, "opendream_bugreport", "name"))
	result("bugreport.type", winget(src, "opendream_bugreport", "type"))
	result("vsync.can-check", winget(src, "opendream_vsync", "can-check"))
	result("clipboard.is-checked", winget(src, "opendream_bugreport_clipboard", "is-checked"))
	result("chat.is-checked", winget(src, "opendream_bugreport_chat", "is-checked"))
	result("screenshot.name", winget(src, "opendream_screenshot", "name"))
	note("got menu")

/client/verb/setmenu()
	set hidden = TRUE
	winset(src, "opendream_reconnect", "name=\"Join again\";is-disabled=true")
	winset(src, "opendream_bugreport_chat", "is-checked=true")
	winset(src, "opendream_vsync", "index=1")
	winset(src, "opendream_debug", "parent=none")
	note("set menu")

/client/verb/hidebugreport()
	set hidden = TRUE
	winset(src, "opendream_bugreport", "parent=none")
	note("hid bugreport")

// tg: client/verb/toggle_fullscreen -> set_fullscreen()
/client/verb/fs_tg(on as num)
	set hidden = TRUE
	winset(src, "mainwindow", "is-fullscreen=[on ? "true" : "false"]")
	result("fs_tg[on]", winget(src, "mainwindow", "is-fullscreen"))
	note("fs_tg [on]")

// TGMC: the menu goes too, and stays gone
/client/verb/fs_tgmc(on as num)
	set hidden = TRUE
	winset(src, "mainwindow", "menu=;is-fullscreen=[on ? "true" : "false"]")
	note("fs_tgmc [on]")

/client/verb/menuback()
	set hidden = TRUE
	winset(src, "mainwindow", "menu=menu")
	note("menu back")

/mob/Login()
	..()
	fdel("events_[ENGINE].txt")
	note("login")

// PERF-11: the round's engine lighting for every player (od_light_force): the menu entry shows checked and disabled
/client/verb/lightforce(on as num)
	set hidden = TRUE
	od_light_force(on)
	note("lightforce [on]")

// PERF-11: the game gives engine light (od_light_plane) or not: the SS14 light look entry is on or off
/client/verb/lightplane(on as num)
	set hidden = TRUE
	if(on)
		od_light_plane(10, 1)
	else
		od_light_plane(null)
	note("lightplane [on]")

// PERF-11 C: the game sets the SS14 light look entry (one check mark) and reads it back
/client/verb/lookset(on as num)
	set hidden = TRUE
	winset(src, "opendream_lightlook", "is-checked=[on ? "true" : "false"]")
	note("lookset [on] got [winget(src, "opendream_lightlook", "is-checked")]")

// PERF-11 B: the SS14 vision mode for every player (od_sight_rays): the menu entry shows it, always disabled
/client/verb/sightrays(on as num)
	set hidden = TRUE
	od_sight_rays(on)
	note("sightrays [on]")

// Each player picks their picture's rule (od_sight_picture_choice): the entry is then a real pick
/client/verb/sightchoice(on as num)
	set hidden = TRUE
	od_sight_picture_choice(on)
	note("sightchoice [on]")

// The game offers zero-g pixel movement (od_zerog_walk_choice): the entry is then a real pick
/client/verb/zgchoice(on as num)
	set hidden = TRUE
	od_zerog_walk_choice(on)
	note("zgchoice [on]")

// The game sets the entry for this session (as test probes do)
/client/verb/zgset(on as num)
	set hidden = TRUE
	winset(src, "opendream_zerogwalk", "is-checked=[on ? "true" : "false"]")
	note("zgset [on]")

// The server's view of this player's pick
/client/verb/zgpick()
	set hidden = TRUE
	note("zgpick [od_zerog_walk(src)] mob [od_zerog_walk(mob)]")

// PHYS-3: pixel movement with gravity, its own offer and pick
/client/verb/gravchoice(on as num)
	set hidden = TRUE
	od_grav_walk_choice(on)
	note("gravchoice [on]")

/client/verb/gravpick()
	set hidden = TRUE
	note("gravpick [od_grav_walk(src)] mob [od_grav_walk(mob)] zg [od_zerog_walk(src)]")
