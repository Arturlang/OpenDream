// MISC-37: bold, italic and strike in maptext. Four columns of 120 px, one face each:
//  0: no font (BYOND: Arial 10pt, no antialias), 1: 'NoSuchFace' 12pt (BYOND: Arial, real Bold and Italic faces),
//  2: Grand9K Pixel 6pt and 3: Pixellari 12pt (game fonts with no bold or italic file: BYOND makes them as GDI does).
// Rows, top down: plain, <b>, <i>, <b><i>, font-weight by style, by class, font-style by style, by class, <s>.
// At the bottom a 64 px row of bold text that wraps in the 120 px box (-D PLAINWRAP: not bold, BYOND reference only).
// by1.png: DreamSeeker 516, map only, zoom 1.

var/list/fonts = list('interface/fonts/Grand9K_Pixel.ttf', 'interface/fonts/Pixellari.ttf')

/world
	view = "15x11"
	maxx = 15
	maxy = 11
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
	maptext_width = 116
	maptext_height = 32

/mob/Login()
	..()
	loc = locate(8, 6, 1)
	var/list/faces = list("", "font-family: 'NoSuchFace'; font-size: 12pt", "font-family: 'Grand9K Pixel'; font-size: 6pt",
		"font-family: 'Pixellari'; font-size: 12pt")
	var/t = "IIH xgj 01"
	var/list/rows = list(t, "<b>[t]</b>", "<i>[t]</i>", "<b><i>[t]</i></b>", "<span style='font-weight: bold'>[t]</span>",
		"<span class='boldc'>[t]</span>", "<span style='font-style: italic'>[t]</span>", "<span class='italc'>[t]</span>",
		"<s>[t]</s>")
	for(var/c in 0 to 3)
		var/x = "[1 + round(c * 120 / 32)]:[(c * 120) % 32]"
		for(var/r in 1 to rows.len)
			var/obj/text/T = new
			T.screen_loc = "[x],[12 - r]"
			T.maptext = faces[c + 1] ? "<span style=\"[faces[c + 1]]\">[rows[r]]</span>" : rows[r]
			client.screen += T
		var/obj/text/W = new
		W.screen_loc = "[x],1"
		W.maptext_height = 64
#ifdef PLAINWRAP
		var/wrap = "Bold words wrap at the edge"
#else
		var/wrap = "<b>Bold words wrap at the edge</b>"
#endif
		W.maptext = faces[c + 1] ? "<span style=\"[faces[c + 1]]\">[wrap]</span>" : wrap
		client.screen += W
