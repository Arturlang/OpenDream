// /tg/ status display marquee (code/game/machinery/status_display.dm, /obj/effect/overlay/status_display_text):
// a display (5,5) shows a text obj in its vis_contents (VIS_INHERIT_LAYER | PLANE | ID, pixel_y -32, pixel_z 32).
// Its maptext is the message three times, maptext_width the whole width, an alpha mask filter with the display's
// "outline" icon (x 3..28, y 8..23 from the top) cuts it to the screen, and animate() loops maptext_x leftwards.
// Text green. In BYOND the text shows only in the screen box and slides left at an even speed, then jumps back.

/world
	view = 3
	maxx = 12
	maxy = 12
	maxz = 1
	fps = 20
	turf = /turf/floor

/client
	fps = 60

/turf/floor
	icon = 's.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/obj/display
	icon = 's.dmi'
	icon_state = "frame"
	layer = 4.1

/obj/marquee
	icon = 's.dmi'
	vis_flags = VIS_INHERIT_LAYER | VIS_INHERIT_PLANE | VIS_INHERIT_ID
	pixel_y = -32
	pixel_z = 32

/obj/marquee/New(loc, line_y, message)
	..()
	var/font = 'fonts/TinyUnicode.ttf'
	font = font
	maptext_y = line_y
	var/marquee_message = "[message]    [message]    [message]"
	// tg's style, its missing ";" before text-align too
	maptext = {"<div style="color:#00FF00;font:12pt 'TinyUnicode'text-align:right" valign="top">[marquee_message]</div>"}
	maptext_width = 600
	maptext_x = 0
#ifndef NOFILTER
	filters += filter(type = "alpha", icon = icon('s.dmi', "outline"))
#endif
#ifndef NOANIM
	// tg: time = line_pair * SCROLL_RATE (0.4 ds a pixel); shorter here
	animate(src, maptext_x = -178 + 22, time = 30, loop = -1)
	animate(maptext_x = 22, time = 0)
#endif

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/obj/display/D = new(locate(5, 5, 1))
	D.vis_contents += new /obj/marquee(null, -4, "SECURITY ALERT LEVEL RED")
