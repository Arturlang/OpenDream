#define RUNECHAT_PLANE 34
#define CHAT_MESSAGE_WIDTH 112
#define APPEARANCE_UI_IGNORE_ALPHA (RESET_COLOR|RESET_TRANSFORM|NO_CLIENT_COLOR|RESET_ALPHA|PIXEL_SCALE)

var/global/list/runechat_fonts = list('fonts/Grand9K_Pixel.ttf', 'fonts/SpessFont.ttf')

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	mob = /mob/talker

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/talker
	icon = 'tiles.dmi'
	icon_state = "mob"

#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif
#ifndef MODE
#define MODE "zoom=0;zoom-mode=distort"
#endif

/mob/talker
	appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE

/mob/talker/var/list/said = list()

// The images and animations of /datum/chatmessage. New ones fade in and push the older ones up.
/mob/talker/proc/runechat(client/C, text, list/classes = list(), color = "#c9a0f0")
	var/complete = "<span style='color: [color]'><span class='center [classes.Join(" ")]'>[text]</span></span>"
	var/list/wh = splittext(C.MeasureText(complete, null, CHAT_MESSAGE_WIDTH), "x")
	var/height = text2num(wh[2])
	for(var/image/old in said)
		old.alpha = 255
		animate(old, alpha = 255, time = 50)
		animate(alpha = 0, time = 7)
		animate(old, pixel_z = old.pixel_z + height, time = 2, flags = ANIMATION_PARALLEL)
	var/image/I = image(loc = src, layer = 1 + 0.0001 * length(said))
	I.plane = RUNECHAT_PLANE
	I.appearance_flags = APPEARANCE_UI_IGNORE_ALPHA | KEEP_APART
	I.alpha = 0
	I.pixel_z = maptext_height
	I.maptext_width = CHAT_MESSAGE_WIDTH
	I.maptext_height = height * 1.25
	I.maptext_x = (CHAT_MESSAGE_WIDTH - 32) * -0.5
	I.maptext = "<span class='maptext'>[complete]</span>"
	said += I
	C.images += I
	animate(I, alpha = 255, time = 2)
	animate(alpha = 255, time = 41)
	animate(alpha = 0, time = 7)

/mob/talker/Login()
	..()
	loc = locate(5, 3, 1)
	winset(src, "map", MODE)
	fdel("events_[ENGINE].txt")
	var/mob/talker/A = new(locate(3, 6, 1))
	A.maptext_height = 32
	var/mob/talker/B = new(locate(7, 6, 1))
	B.maptext_height = 36
	B.transform = turn(matrix(1.25, 0, 0, 0, 1.25, 0), 90)
	speakers = list(A, B)
	MeasureTextAll(client) // Makes sure the fonts are loaded
#ifndef OPENDREAM
	sleep(20)
	talk()
#endif

/mob/talker/var/list/speakers

/mob/talker/verb/talk()
	var/mob/talker/A = speakers[1]
	var/mob/talker/B = speakers[2]
	A.runechat(client, "Hello there.")
	B.runechat(client, "TO ME MY MEN!!", list("yell"), "#e05050")
	runechat(client, "beeps quietly.", list("small"), "#ffffff")
	text2file("ready", "events_[ENGINE].txt")
	sleep(8)
	A.runechat(client, "This one is long enough to need three lines, I'd say, or it's two.", list(), "#80f0a0")
	B.runechat(client, "\icon[image('chat_icons.dmi', icon_state = "emote")]<b>Bob</b> looks around.", list("italics", "emote"), "#a0c0f0")
	runechat(client, "Short.")
	sleep(8)
	A.runechat(client, "Third (g, j, y) +mix+?")

/proc/MeasureTextAll(client/C)
	for(var/class in list("maptext", "small", "italics", "yell"))
		C.MeasureText("<span class='[class]'>Fonts</span>", null, 112)
