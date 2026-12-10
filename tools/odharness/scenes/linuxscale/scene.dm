// LINUX-1..3: window sizes, mouse mapping and text under an OS display scale (Linux, Wayland or X11 dpi).
// A click on a turf writes "click X Y" to events_od.txt. Verb "child" shows the 320x200 child window.
/world
	view = 5
	maxx = 11
	maxy = 11
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tile.dmi'
	icon_state = "a"

var/global/fs = 0

// Turf 1,1 toggles fullscreen (MISC-47 check with real clicks on a client with no test probe)
/turf/floor/Click()
	ev("click [x] [y]")
	if(x == 1 && y == 1)
		fs = !fs
		winset(usr, "mainwindow", "is-fullscreen=[fs ? "true" : "false"]")

/mob
	icon = 'tile.dmi'
	icon_state = "me"

#ifdef OPENDREAM
#define EVENTS "events_od.txt"
#else
#define EVENTS "events_by.txt"
#endif

/proc/ev(t)
	text2file("[t]\n", EVENTS)

/world/New()
	..()
	fdel(EVENTS)

/mob/Login()
	..()
	loc = locate(6, 6, 1)
	for(var/i in 1 to 12)
		src << "Line [i]: The quick brown fox jumps over the lazy dog 0123456789."
	ev("login")

/mob/verb/child()
	winshow(src, "child", 1)
	src << output("Child window text, 320x200 skin size.", "cout")
	src << browse("<html><body style='margin:2px;font:13px sans-serif;background:#fff'>Browser text: The quick brown fox jumps over the lazy dog 0123456789.</body></html>", "window=cbrowser")

/mob/verb/fullscreen(v as num)
	winset(src, "mainwindow", "is-fullscreen=[v ? "true" : "false"]")
