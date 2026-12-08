#define CHAT_MESSAGE_WIDTH 112
#define APPEARANCE_UI_IGNORE_ALPHA (RESET_COLOR|RESET_TRANSFORM|NO_CLIENT_COLOR|RESET_ALPHA|PIXEL_SCALE)

var/global/list/runechat_fonts = list('fonts/Grand9K_Pixel.ttf', 'fonts/SpessFont.ttf')

/world
	view = 6
	maxx = 13
	maxy = 13
	maxz = 1
	turf = /turf/floor
	mob = /mob/talker

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/talker

// world.log and measure.txt (BYOND's -invisible server keeps no log)
/proc/mlog(t)
	world.log << t
	text2file(t, "measure.txt")

// Runechat as /tg/ code/datums/chatmessage.dm makes it: MeasureText, then an image with the maptext
/proc/runechat(client/C, turf/T, tag, text, list/classes = list(), color = "#c9a0f0")
	var/complete = "<span style='color: [color]'><span class='center [classes.Join(" ")]'>[text]</span></span>"
	var/list/wh = splittext(C.MeasureText(complete, null, CHAT_MESSAGE_WIDTH), "x")
	var/mheight = text2num(wh[2])
	var/image/I = image(loc = T, layer = 1)
	I.plane = 34 // RUNECHAT_PLANE
	I.appearance_flags = APPEARANCE_UI_IGNORE_ALPHA | KEEP_APART
	I.maptext_width = CHAT_MESSAGE_WIDTH
	I.maptext_height = mheight * 1.25
	I.maptext_x = (CHAT_MESSAGE_WIDTH - 32) * -0.5
	I.maptext = "<span class='maptext'>[complete]</span>"
	C.images += I
	mlog("MEASURE [tag] [wh[1]]x[wh[2]]")

/mob/talker/Login()
	..()
	loc = locate(7, 7, 1)
#ifdef ZOOM2
	winset(src, "map", "zoom=2;zoom-mode=normal")
#else
	winset(src, "map", "zoom=1;zoom-mode=normal")
#endif
	var/image/R = image('chat_icons.dmi', icon_state = "radio")
	var/image/E = image('chat_icons.dmi', icon_state = "emote")
	var/icon/L9 = icon('lang.dmi', "lang")
	L9.Scale(9, 9)
	var/icon/L16 = icon('lang.dmi', "lang")
	var/image/BAD = image('chat_icons.dmi', icon_state = "nosuchstate")
#if defined(MANY) || defined(MANYICON)
	// Cost: 200 two-line runechat maptexts, no MeasureText (-D MANY: no icons, -D MANYICON: two icons each)
	for(var/i in 0 to 199)
		var/image/I = image(loc = locate(1 + i % 13, 1 + round(i / 13) % 13, 1), layer = 1)
		I.plane = 34
		I.appearance_flags = APPEARANCE_UI_IGNORE_ALPHA | KEEP_APART
		I.maptext_width = CHAT_MESSAGE_WIDTH
		I.maptext_height = 30
		I.maptext_x = -40
		I.pixel_y = (i % 3) * 4
#ifdef MANYICON
		I.maptext = "<span class='maptext'><span style='color: #c9a0f0'><span class='center'>\icon[R]&nbsp;\icon[L9]Message [i] is long enough to wrap.</span></span></span>"
#else
		I.maptext = "<span class='maptext'><span style='color: #c9a0f0'><span class='center'>Message [i] is long enough to wrap.</span></span></span>"
#endif
		client.images += I
	// Something moves, so each frame is drawn
	var/obj/O = new(locate(7, 7, 1))
	O.icon = 'tiles.dmi'
	O.icon_state = "mob"
	animate(O, pixel_x = 32, time = 10, loop = -1)
	animate(pixel_x = 0, time = 10)
	return
#endif
	mlog("ICONTEXT [length("\icon[R]")] \icon[R]")
	// The same text with and without icons, measured with no width (no wrap)
	var/list/twins = list(
		"plain" = "Hello there.",
		"tgmc" = "\icon[R]&nbsp;Hello there.",
		"bare" = "\icon[R]Hello there.",
		"nbsp" = "&nbsp;Hello there.",
		"two" = "\icon[R]\icon[R]",
		"big" = "\icon[L16]",
		"bigtext" = "a\icon[L16]",
		"null" = "\icon[null]Hello there.",
		"bad" = "\icon[BAD]Hello there.",
		"smallplain" = "<span class='small'>beeps.</span>",
		"smallicon" = "<span class='small'>\icon[R]beeps.</span>",
		"emoteplain" = "<span class='italics'><b>Bob</b> looks around.</span>",
		"emoteicon" = "<span class='italics'>\icon[E]<b>Bob</b> looks around.</span>",
		"br" = "\icon[R]<br>Hello")
	for(var/k in twins)
		var/list/wh = splittext(client.MeasureText("<span class='maptext'>[twins[k]]</span>"), "x")
		mlog("MEASURE twin_[k] [wh[1]]x[wh[2]]")
	// Wrapped at 112 (runechat width)
	var/list/wrapped = list(
		"s2plain" = "<span class='italics'><b>Bob</b> looks around and scratches his head slowly.</span>",
		"s2icon" = "<span class='italics'>\icon[E]<b>Bob</b> looks around and scratches his head slowly.</span>",
		"s2icon2" = "<span class='italics'><b>Bob</b> looks around and scratches \icon[E] his head slowly.</span>",
		"s3plain" = "<span class='italics'><b>Bob</b> looks around and scratches his head slowly, then he sits down.</span>",
		"s3icon" = "<span class='italics'>\icon[E]<b>Bob</b> looks around and scratches his head slowly, then he sits down.</span>",
		"g2plain" = "This line wraps with a big icon in the second line.",
		"g2icon9" = "\icon[R]This line wraps with a big icon in the second line.",
		"g2big1" = "\icon[L16]This line wraps with a big icon in the second line.",
		"g2big2" = "This line is long enough that it wraps \icon[L16] here.",
		"g3big2" = "This line is long enough that it wraps \icon[L16] and goes on to a third line.",
		"g1big" = "\icon[L16]Hello",
		"g3plain" = "This line is long enough that it wraps and goes on to a third line.")
	for(var/k in wrapped)
		var/list/wh = splittext(client.MeasureText("<span class='maptext'><span class='center'>[wrapped[k]]</span></span>", null, CHAT_MESSAGE_WIDTH), "x")
		mlog("MEASURE wrap_[k] [wh[1]]x[wh[2]]")
	// Left column x 2, right column x 6; a message on every second row
	runechat(client, locate(2, 9, 1), "emote", "\icon[E]<b>Bob</b> looks around.", list("italics", "emote"), "#a0c0f0")
	runechat(client, locate(6, 9, 1), "radio_lang", "\icon[R]&nbsp;\icon[L9]Hello crew.", list("virtual-speaker"))
	runechat(client, locate(2, 7, 1), "tgmc", "\icon[R]&nbsp;Hello there.")
	runechat(client, locate(6, 7, 1), "between", "Hello \icon[R] world")
	runechat(client, locate(2, 5, 1), "big", "Big \icon[L16] icon")
	runechat(client, locate(6, 5, 1), "wrap", "This line is long enough to wrap \icon[R] with an icon in it here.")
	runechat(client, locate(2, 3, 1), "null", "\icon[null]Null icon")
	runechat(client, locate(6, 3, 1), "badstate", "\icon[BAD]Bad state")
	runechat(client, locate(2, 1, 1), "only", "\icon[R]")
	runechat(client, locate(6, 1, 1), "small", "\icon[R]beeps.", list("small"), "#ffffff")
	runechat(client, locate(10, 9, 1), "emotewrap", "\icon[E]<b>Bob</b> looks around and scratches his head slowly.", list("italics", "emote"), "#a0c0f0")
	runechat(client, locate(10, 5, 1), "bigwrap", "This line wraps with a \icon[L16] big icon in the second line.")
	runechat(client, locate(10, 1, 1), "after", "Hello there.\icon[R]")
	runechat(client, locate(2, 11, 1), "br", "\icon[R]<br>Hello")
	runechat(client, locate(6, 11, 1), "brtext", "Hello<br>Hello")
	runechat(client, locate(10, 7, 1), "emotewrapplain", "<b>Bob</b> looks around and scratches his head slowly.", list("italics", "emote"), "#a0c0f0")
	runechat(client, locate(10, 3, 1), "bigline2", "This line is long enough that it wraps \icon[L16] here.")
	runechat(client, locate(2, 13, 1), "smallplain", "beeps.", list("small"), "#ffffff")
	runechat(client, locate(6, 13, 1), "emoteplain", "<b>Bob</b> looks around.", list("italics", "emote"), "#a0c0f0")
	runechat(client, locate(10, 13, 1), "smallbig", "\icon[L16]beeps.", list("small"), "#ffffff")
	runechat(client, locate(10, 11, 1), "bigfirst", "\icon[L16]Big icon first and a long line here.")
