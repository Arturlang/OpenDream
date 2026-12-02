// Boolean skin properties through winget(), with the values BYOND gives (parity skin suite golden).
// The check verb writes "name<TAB>value" lines to results_od.txt.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/mob
	icon = 'arrow.dmi'
	icon_state = "arrow"

/client/verb/noop()
	set hidden = TRUE

/client/proc/wrap(v)
	winset(src, "lbl", "text-wrap=[v]")
	sleep(1)
	. = winget(src, "lbl", "text-wrap")
	winset(src, "lbl", "text-wrap=false")

/client/verb/check()
	set hidden = TRUE
	var/list/r = list()
	for(var/v in list("on", "TRUE", "2", "-1", "yes", "1", "true"))
		r["text-wrap=[v]"] = wrap(v)
	r["mainwindow.is-visible"] = winget(src, "mainwindow", "is-visible")
	r["mainwindow.is-maximized"] = winget(src, "mainwindow", "is-maximized")
	r["mainwindow.is-fullscreen"] = winget(src, "mainwindow", "is-fullscreen")
	winset(src, "win2", "is-visible=1")
	sleep(2)
	r["win2"] = winget(src, "win2", "is-visible;is-minimized;is-maximized")
	winset(src, "win2", "is-visible=false")
	r["m_item.is-disabled"] = winget(src, "m_item", "is-disabled")
	winset(src, "m_item", "is-disabled=true")
	sleep(1)
	r["m_item.is-disabled=true"] = winget(src, "m_item", "is-disabled")
	winset(src, "m_item", "is-disabled=false")
	r["f5"] = winget(src, "f5", "pass-through;is-disabled")
	var/out = ""
	for(var/k in r)
		out += "[k]\t[r[k]]\n"
	fdel("results_od.txt")
	text2file(out, "results_od.txt")
