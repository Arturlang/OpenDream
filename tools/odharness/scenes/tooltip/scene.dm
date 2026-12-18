// UI-42: tooltips flicker for some players. The tooltip of /tg/ and TGMC: a hidden browser control
// mainwindow.tooltip; MouseEntered on a HUD button sends the text to its page (tooltip.html: the same steps), which
// sizes, places and shows the control by winset; MouseExited hides it. Map 640x480, view 7 (480x480, 80 px bars).
// Buttons: mid 8,8 (short text), long 5,8 (text wider than the 298 px box), low 8,1 (bottom row: the tooltip goes
// above), edge 15,2 (right edge). Log: events_<engine>.txt, a line "in NAME" / "out NAME" each mouse event.
/world
	view = 7
	maxx = 20
	maxy = 20
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/var/global/list/tip_log = list()

/proc/tip_note(t)
	global.tip_log += t
	text2file(t, "events_od.txt")

/world/New()
	fdel("events_od.txt")
	..()

/obj/tipbutton
	icon = 'tiles.dmi'
	icon_state = "floor"
	color = "#4060c0"
	var/tip = ""

/obj/tipbutton/MouseEntered(location, control, params)
	tip_note("in [name]")
	var/client/C = usr.client
	C << output(list2params(list(32, "mainwindow.tooltip")), "mainwindow.tooltip:tooltip.init")
	var/p = {"{ "cursor": "[params]", "screenLoc": "[screen_loc]" }"}
	C << output(list2params(list(p, 15, 15, "<h1>[name]</h1><p>[tip]</p>")), "mainwindow.tooltip:tooltip.update")

/obj/tipbutton/MouseExited()
	tip_note("out [name]")
	winshow(usr, "mainwindow.tooltip", FALSE)

/proc/tipbutton(client/C, name, loc, tip)
	var/obj/tipbutton/B = new
	B.name = name
	B.screen_loc = loc
	B.tip = tip
	C.screen += B

/mob/Login()
	..()
	loc = locate(10, 10, 1)
	src << browse(file2text("tooltip.html"), "window=mainwindow.tooltip")
	tipbutton(client, "mid", "8,8", "Short text.")
	tipbutton(client, "long", "5,8", "A long description that does not fit in one line of the tooltip box, so the box is as wide as it may be and the text wraps.")
	tipbutton(client, "low", "8,1", "On the bottom row the tooltip goes above the button.")
	tipbutton(client, "edge", "15,2", "At the right edge of the view.")
