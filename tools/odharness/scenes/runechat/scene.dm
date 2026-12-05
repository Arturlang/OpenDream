#define RUNECHAT_PLANE 30
#define CHAT_MESSAGE_WIDTH 112

// In the resources, so both engines can use the fonts by family name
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

/obj/runechat_master
	appearance_flags = PLANE_MASTER
	plane = RUNECHAT_PLANE
	screen_loc = "1,1"

/obj/runechat_master/New()
	..()
	filters += filter(type = "drop_shadow", x = 0, y = -2, size = 4, color = "#04080FAA")

/proc/runechat(client/C, atom/target, text, classes = "", color = "#c9a0f0", lift = 0)
	var/complete = "<span style='color: [color]'><span class='center [classes]'>[text]</span></span>"
	var/list/wh = splittext(C.MeasureText(complete, null, CHAT_MESSAGE_WIDTH), "x")
	var/mheight = text2num(wh[2])
	var/image/I = image(loc = target, layer = 1)
	I.plane = RUNECHAT_PLANE
	I.appearance_flags = RESET_COLOR|RESET_TRANSFORM|NO_CLIENT_COLOR|RESET_ALPHA|PIXEL_SCALE|KEEP_APART
	I.pixel_z = lift
	I.maptext_width = CHAT_MESSAGE_WIDTH
	I.maptext_height = mheight * 1.25
	I.maptext_x = (CHAT_MESSAGE_WIDTH - 32) * -0.5
	I.maptext = "<span class='maptext'>[complete]</span>"
	C.images += I
	world.log << "MEASURE [classes] [wh[1]]x[wh[2]]"

/mob/talker/Login()
	..()
	loc = locate(5, 3, 1)
#ifndef ZOOM1
	winset(src, "map", "zoom=2;zoom-mode=normal")
#else
	winset(src, "map", "zoom=1;zoom-mode=normal")
#endif
	client.screen += new /obj/runechat_master
	var/mob/talker/A = new(locate(3, 6, 1))
	var/mob/talker/B = new(locate(7, 6, 1))
	runechat(client, src, "Hello there, this line is long enough to wrap twice.")
	runechat(client, A, "TO ME MY MEN!!", "yell", "#e05050")
	runechat(client, B, "looks around.", "italics emote", "#a0c0f0")
	var/obj/O = new(locate(5, 7, 1))
	O.icon = 'tiles.dmi'
	O.icon_state = "mob"
	runechat(client, O, "beeps quietly.", "small", "#ffffff")
