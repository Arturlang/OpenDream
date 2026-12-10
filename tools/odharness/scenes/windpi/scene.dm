// MISC-52: window geometry units at a display scale. BYOND 516 takes skin pos and size, browse() size and winget
// pos/size in display pixels; pages see devicePixelRatio = the display scale (tgui drag.ts, tg's browser.dm).
// page.html has tgui's geometry code; the probe calls it and reads window.R.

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

/proc/page_for(id)
	return replacetext(file2text("page.html"), "WINDOW_ID", id)

// A TGUI window: a browse() popup with no title bar, laid out by its page
/mob/verb/tgopen()
	src << browse(page_for("tgwin"), "window=tgwin;titlebar=0;can_resize=0;can_minimize=0;auto_format=0")

// A plain browse() popup with a size (tg's /datum/browser: width * dpi when the ui_scale pref is on)
/mob/verb/plainpop(s as text)
	src << browse(page_for("plain"), "window=plain;size=[s]")

// MISC-53: a resizable popup, and BYOND's list input
/mob/verb/rpop()
	src << browse(page_for("rpop"), "window=rpop;size=300x200;can_resize=1")

/mob/verb/listin()
	var/v = input(src, "Pick one", "L") as null|anything in list("a", "b", "c")
	world.log << "listin [v]"

/mob/verb/plainclose()
	src << browse(null, "window=plain")

// The skin window, with tgui's page in its browser
/mob/verb/skinshow()
	winset(src, "skinwin", "is-visible=true")
	src << browse(page_for("skinwin"), "window=skinwin")

/mob/verb/dmset(w as text, p as text)
	winset(src, w, p)
