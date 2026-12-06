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
