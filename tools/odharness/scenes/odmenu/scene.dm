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

/// Adds one option to the client's OpenDream menu
/client/proc/menu_option(id, name, command, parent = "opendream_game", group = "")
	winset(src, id, list("parent" = parent, "name" = name, "command" = command, "can-check" = command ? "true" : "false", "group" = group))

// The game's own options, as a game adds them at login. Before this the client shows none of them.
/client/verb/declare()
	set hidden = TRUE
	menu_option("opendream_enginelight", "Engine lighting", ".opendream engine_lighting")
	menu_option("opendream_lightlook", "Cast shadows", ".opendream light_look")
	menu_option("opendream_lightfx", "Light effects", "")
	menu_option("opendream_lightfx_anim", "Animated lights", ".opendream light_anim", "opendream_lightfx")
	menu_option("opendream_lightfx_fill", "Shadow fill", ".opendream light_shadow_fill_on", "opendream_lightfx")
	menu_option("opendream_lightfx_feather", "Feathering", ".opendream light_feather_on", "opendream_lightfx")
	menu_option("opendream_lightfx_wallfade", "Walls fade", ".opendream light_wall_fade", "opendream_lightfx")
	menu_option("opendream_sightrays", "Line of sight", ".opendream sight_picture")
	menu_option("opendream_zerogwalk", "Zero-g pixel movement", ".opendream zerog_walk")
	menu_option("opendream_gravwalk", "Pixel movement with gravity", ".opendream grav_walk")
	menu_option("scene_visuals", "Visuals", "")
	menu_option("opendream_shuttlecam", "Shuttle camera", "", "scene_visuals")
	menu_option("opendream_shuttlecam_ship", "Ship up", ".opendream shuttle_camera 0", "opendream_shuttlecam")
	menu_option("opendream_shuttlecam_world", "World up", ".opendream shuttle_camera 1", "opendream_shuttlecam")
	menu_option("scene_newer", "From a newer client", ".opendream no_such_option")
	// Options of the game's own: they run its verbs
	menu_option("scene_fog", "Thick fog", "setfog \[\[scene_fog.is-checked]]")
	menu_option("scene_hud", "Hud size", "")
	menu_option("scene_hud_small", "Small", "sethud 1", "scene_hud", "scene_hud")
	menu_option("scene_hud_large", "Large", "sethud 2", "scene_hud", "scene_hud")
	note("declared")

/client/verb/namemenu()
	set hidden = TRUE
	winset(src, "opendream_game", "name=\"My Station\"")
	note("named")

/client/verb/setfog(on as num)
	set hidden = TRUE
	note("fog [on]")

/client/verb/sethud(size as num)
	set hidden = TRUE
	note("hud [size]")

/client/verb/camread()
	set hidden = TRUE
	note("camread [od_shuttle_camera(src)]")

/client/verb/camset(mode as text)
	set hidden = TRUE
	winset(src, "opendream_shuttlecam_[mode]", "is-checked=true")
	note("camset [mode]")
