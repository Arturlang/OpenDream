// /tg/'s xenobio console HUD (TG-30): maptext "monkeys\nslimes/max" in Spess Font 6pt, line-height 1.4 outside and
// 1.9 inside, text-align center in the inner span, maptext_x 5, maptext_y 2, on a screen object at WEST:6,CENTER:-4.
// a: as tg; b: no text-align; c: no inner line-height; d: one line.
#define SPESS(text) "<span style='font-family: \"Spess Font\"; font-size: 6pt; line-height: 1.4; -dm-text-outline: 1px black'>[text]</span>"
#define XENO(text) SPESS("<span style='color: #FFFFFF; text-align: center; line-height: 1.9; '>[text]</span>")

/world
	view = "19x15"
	maxx = 40
	maxy = 30
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = null

/obj/hud
	icon = 'tiles.dmi'
	icon_state = "hud"
	maptext_x = 5
	maptext_y = 2

/obj/hud/New(loc, where, text)
	..()
	screen_loc = where
	maptext = text

/mob/Login()
	..()
	loc = locate(20, 15, 1)
	var/font = 'fonts/SpessFont.ttf'
	font = font
	client.screen += new /obj/hud(null, "WEST:6,CENTER:-4", XENO("0\n0/5"))
	client.screen += new /obj/hud(null, "WEST+3,CENTER:-4", SPESS("<span style='color: #FFFFFF; line-height: 1.9; '>0\n0/5</span>"))
	client.screen += new /obj/hud(null, "WEST+6,CENTER:-4", SPESS("<span style='color: #FFFFFF; text-align: center; '>0\n0/5</span>"))
	client.screen += new /obj/hud(null, "WEST+9,CENTER:-4", XENO("0/5"))
