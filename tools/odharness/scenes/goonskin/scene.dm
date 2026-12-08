// Goonstation's main window (interface/skin.dmf), cut down: the map and the right pane (rpane: a splitter with the
// info control over the chat), the input bar under them. The chat is an output control here, not a browser.
// GOON-1: the chat must end at the bottom of the window. GOON-2: admin verb categories start with "🇦" (Goon's
// ADMIN_CAT_PREFIX, a regional indicator).
/world
	view = 5
	maxx = 11
	maxy = 11
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'

/mob/Login()
	..()
	loc = locate(6, 6, 1)
	winset(src, null, "rpanewindow.left=infowindow")
	for(var/i in 1 to 60)
		src << "chat line [i]"
	src << "LAST LINE"

/mob/Stat()
	statpanel("Status")
	stat("Map:", "Cogmap 2")

/mob/verb/say_hi()
	set category = "Commands"
	usr << "hi"

/mob/verb/debug_one()
	set category = "🇦Debug"
	usr << "debug"

/mob/verb/atom_one()
	set category = "🇦Atom"
	usr << "atom"

// GOON-3: the skin menu's "Use /TG/ style controls" runs "toggle-client-setting tg_controls"; the verb takes
// "as anything in" a list. Also typed args of "text|null" and "num|null" verbs. Each logs what it got.
var/list/goon_settings = list("tg_controls" = FALSE, "tg_layout" = FALSE)

/client/verb/toggle_client_setting(setting as anything in global.goon_settings)
	set hidden = TRUE
	set name = "toggle-client-setting"
	world.log << "GOON3 toggle [setting]"

/client/verb/shot_arg(arg as text|null)
	set hidden = TRUE
	set name = "shot-arg"
	world.log << "GOON3 text [arg]"

/client/verb/num_arg(n as num|null)
	set hidden = TRUE
	set name = "num-arg"
	world.log << "GOON3 num [n + 1]"
