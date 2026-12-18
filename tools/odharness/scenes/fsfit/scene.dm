// UI-45: /tg/ (client/set_fullscreen) and TGMC set is-fullscreen, then at once read the window's sizes (fit_viewport:
// winget mainwindow.split / mapwindow size) and set the splitter from them. BYOND has the window at its new size
// when the winset returns. OD switched the window mode some frames later: the wingets in the same proc gave the old
// windowed sizes, and the splitter was set for a window that no longer had that size.
// Verb fsfit N: is-fullscreen=N, then at once the sizes (first), then the same 1 s later (settled); to events_od.txt.

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/Login()
	..()
	loc = locate(5, 5, 1)

// TGMC client/New: set_fullscreen(prefs.fullscreen_mode) before the client has its skin: the window must end fullscreen
/client/New()
	winset(src, "mainwindow", "is-fullscreen=true")
	. = ..()

/mob/verb/fsfit(n as num)
	set hidden = 1
	winset(src, "mainwindow", "is-fullscreen=[n ? "true" : "false"]")
	var/first = "[winget(src, "mainwindow", "size")] [winget(src, "split", "size")] [winget(src, "map", "size")]"
	sleep(10)
	var/settled = "[winget(src, "mainwindow", "size")] [winget(src, "split", "size")] [winget(src, "map", "size")]"
	text2file("fsfit [n]|[first]|[settled]", "events_od.txt")
