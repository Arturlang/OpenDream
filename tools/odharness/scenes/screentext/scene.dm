// TGMC screen texts (T55) and action button maptext (T56), copied from the game:
//  hive:   /atom/movable/screen/text/screen_text/queen_order with HUD_ANNOUNCEMENT_FORMATTING (centre)
//  squad:  .../picture/potrait/custom_mugshot (send order), left, a 64x64 picture, colour purple
//  order:  .../command_order/automated, 20pt, centre
//  nuke:   /atom/movable/screen/text/screen_timer (480x480 box, offset 150,-70, align='top', no valign)
//  boxes A-E: valign none, top, middle, bottom, and align='top' (96x64, a green box under each)
//  keys:   MAPTEXT("Q") on a 32x32 icon (keybind), TINY_UNICODE "READY", <font size = 2> countdown in vis_contents
// The game puts hive, squad and order all at "LEFT,TOP-3"; here they are on other rows so they do not cover each other.
// The styles keep TGMC's unquoted style= values. Fonts are TGMC's (interface/fonts).

#define TITLE(text, align) {"<span style='font-family: "F25 Bank"; font-size: 12pt; line-height: 1.25; text-align: [align]'><u>[text]</u></span>"}
#define BODY(text, align) {"<span style='font-family: "F25 Bank"; font-size: 10pt; line-height: 1; text-align: [align]; -dm-text-outline: 1px black'>[text]</span>"}
#define HUDMSG(title, text, align) (TITLE(title, align) + "<br>" + BODY(text, align))

var/list/fonts = list('interface/fonts/f25_bank.ttf', 'interface/fonts/Grand9K_Pixel.ttf', 'interface/fonts/TinyUnicode.ttf')

/world
	view = "15x15"
	maxx = 15
	maxy = 15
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

/obj/text/hive
	screen_loc = "LEFT,TOP-5"
	maptext_width = 456
	maptext_height = 128
	maptext_x = 12
	maptext_y = -64

/obj/text/squad
	screen_loc = "LEFT,TOP-3"
	maptext_width = 480
	maptext_height = 64
	maptext_x = 66
	maptext_y = 0
	color = "purple"

/obj/text/order
	screen_loc = "LEFT,TOP-8"
	maptext_width = 480
	maptext_height = 64

/obj/text/nuke
	screen_loc = "CENTER-7,CENTER-7"
	maptext_width = 480
	maptext_height = 480
	maptext_x = 150
	maptext_y = -70

/obj/box
	icon = 'tiles.dmi'
	icon_state = "mark"
	mouse_opacity = 0
	maptext_width = 96
	maptext_height = 64

/obj/key
	icon = 'tiles.dmi'
	icon_state = "mark"
	mouse_opacity = 0

/obj/countdown
	color = "#d1d1d1"
	pixel_x = 5
	pixel_y = 8
	appearance_flags = KEEP_APART|RESET_COLOR
	mouse_opacity = 0

/obj/plain
	icon = null

/proc/box(loc, text)
	var/obj/plain/O = new
	O.screen_loc = loc
	O.maptext_width = 96
	O.maptext_height = 64
	O.maptext = text
	var/obj/box/B = new
	B.screen_loc = loc
	B.maptext = null
	B.transform = matrix(3, 0, 32, 0, 2, 16)
	return list(B, O)

/mob/Login()
	..()
	loc = locate(8, 8, 1)
	var/obj/text/hive/H = new
	H.maptext = "<span class='maptext' style=font-size:16pt;text-align:center valign='top'>[HUDMSG("HIVE MESSAGE", "Attack the marines at the landing zone", "center")]</span>"
	client.screen += H
	var/obj/text/squad/S = new
	var/image/face = image('face.dmi', icon_state = "face")
	S.overlays += face
	S.maptext = "<span class='maptext' style=font-size:20pt;text-align:left valign='top'>[HUDMSG("Squad Charlie Announcement", "TEST ISSUE", "left")]</span>"
	client.screen += S
	var/obj/text/order/O = new
	O.maptext = "<span class='maptext' style=font-size:20pt;text-align:center valign='top'>Orbital bombardment</span>"
	client.screen += O
	var/obj/text/nuke/N = new
	N.maptext = "<span class='maptext' style=font-size:12pt;text-align:center; align='top'>Nuke ACTIVE: 03:12</span>"
	client.screen += N
	client.screen += box("1,3", "<span class='maptext'>A none</span>")
	client.screen += box("4,3", "<span class='maptext' valign='top'>B top</span>")
	client.screen += box("7,3", "<span class='maptext' valign='middle'>C middle</span>")
	client.screen += box("10,3", "<span class='maptext' valign='bottom'>D bottom</span>")
	client.screen += box("13,3", "<span class='maptext' align='top'>E align</span>")
	var/obj/key/K = new
	K.screen_loc = "2,1"
	K.maptext = "<span class='maptext'>Q</span>"
	client.screen += K
	var/obj/key/R = new
	R.screen_loc = "4,1"
	R.maptext = "<span style='font-family: \"TinyUnicode\"; font-size: 12pt; line-height: 0.75; -dm-text-outline: 1px black'><span class='center'>READY</span></span>"
	client.screen += R
	var/obj/key/C = new
	C.screen_loc = "6,1"
	var/obj/countdown/D = new
	D.maptext = "<font size = 2>12.5</font>"
	C.vis_contents += D
	client.screen += C
	var/obj/key/A = new
	A.screen_loc = "8,1"
	var/obj/plain/alt = new
	alt.maptext = "<span class='maptext'>E</span>"
	alt.pixel_y = 22
	A.overlays += alt
	var/obj/plain/norm = new
	norm.maptext = "<span class='maptext'>F</span>"
	A.overlays += norm
	client.screen += A
