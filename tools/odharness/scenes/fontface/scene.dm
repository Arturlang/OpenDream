// T61: maptext in a face the client does not have. BYOND draws it in Arial.
//  mission: TGMC's mission start message (marine_dropship.dm, screen_text/picture, HUD_ANNOUNCEMENT_FORMATTING).
//           It asks for "F25 Bank"; the family name in f25_bank.ttf is "F25 Bank Printer", so no face matches.
//  plain:   no font at all (the map has no font-family).
//  missing: font-family 'NoSuchFace' 10pt.  arial: font-family Arial 12pt.  small: a long line at 8pt.
//  Below them, six columns of three lines (line spacing): Grand9K Pixel 6pt line-height 1 with <br>, the same
//  wrapped, TGMC's .maptext class (line-height 1.0) with <br>, Arial 10pt line-height 1 wrapped, Arial 10pt
//  line-height 2 with <br>, Grand9K Pixel 6pt normal wrapped.
// The map has TGMC's maptext style but no font-family. -D ZOOM2: the map at zoom 2 (BYOND reference only).

#define TITLE(text, align) {"<span style='font-family: "F25 Bank"; font-size: 12pt; line-height: 1.25; text-align: [align]'><u>[text]</u></span>"}
#define BODY(text, align) {"<span style='font-family: "F25 Bank"; font-size: 10pt; line-height: 1; text-align: [align]; -dm-text-outline: 1px black'>[text]</span>"}

var/list/fonts = list('interface/fonts/f25_bank.ttf', 'interface/fonts/Grand9K_Pixel.ttf')

/world
	view = "15x9"
	maxx = 15
	maxy = 9
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = null

/obj/text
	mouse_opacity = 0
	maptext_width = 476
	maptext_height = 32
	maptext_x = 4

/proc/row(loc, text)
	var/obj/text/T = new
	T.screen_loc = loc
	T.maptext = text
	return T

/mob/Login()
	..()
	loc = locate(8, 5, 1)
#ifdef ZOOM2
	winset(src, "map", "zoom=2")
#endif
	var/list/columns = list(
		"<span style=\"font-family: 'Grand9K Pixel'; font-size: 6pt; line-height: 1\">Hx<br>Hx<br>Hx</span>",
		"<span style=\"font-family: 'Grand9K Pixel'; font-size: 6pt; line-height: 1\">Hx Hx Hx</span>",
		"<span class='maptext'>Hx<br>Hx<br>Hx</span>",
		"<span style=\"font-family: 'NoSuchFace'; font-size: 10pt; line-height: 1\">Hx Hx Hx</span>",
		"<span style=\"font-family: 'NoSuchFace'; font-size: 10pt; line-height: 2\">Hx<br>Hx<br>Hx</span>",
		"<span style=\"font-family: 'Grand9K Pixel'; font-size: 6pt\">Hx Hx Hx</span>")
	var/list/widths = list(80, 16, 80, 22, 80, 16)
	for(var/i in 0 to 5)
		var/obj/text/T = row("[1 + round(i * 80 / 32)]:[(i * 80) % 32],1", "<span valign='top'>[columns[i + 1]]</span>")
		T.maptext_width = widths[i + 1]
		T.maptext_height = 96
		T.maptext_x = 0
		client.screen += T
	var/obj/text/M = row("1,8", "<span class='maptext' style=font-size:20pt;text-align:left valign='top'>[TITLE("Operation Crimson Dawn", "left")]<br>[BODY("LV-624<br>2185-12-07 14:32<br>36th Marine LRPRR Platoon<br>Squad Marine, John Doe", "left")]</span>")
	M.maptext_height = 64
	client.screen += M
	client.screen += row("1,7", "Plain Hxgj 0123")
	client.screen += row("1,6", "<span style=\"font-family: 'NoSuchFace'; font-size: 10pt\">Missing face Hxgj 0123</span>")
	client.screen += row("1,5", "<span style=\"font-family: Arial; font-size: 12pt\">Arial 12pt Hxgj 0123</span>")
	client.screen += row("1,4", "<span style=\"font-family: 'NoSuchFace'; font-size: 8pt\">The quick brown fox jumps over the lazy dog 0123456789</span>")
