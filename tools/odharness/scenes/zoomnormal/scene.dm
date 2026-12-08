// zoom-mode "normal" (the default of a map control): at a zoom that is not a whole number, each source pixel
// keeps its share of the screen: the pixels on its edge blend with the neighbour. With nearest sampling a 1 px
// line was 1 or 2 screen pixels wide by its place (TGMC's thin warning stripes flickered while walking).
// Black floor; each tile has four white vertical lines, 1 px wide. The eye glides east and west all the time:
// during a glide the view is at a part of a pixel.

/world
	view = 3
	maxx = 9
	maxy = 7
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "white"

var/icon/line_icon

/turf/floor/New()
	..()
	if(!line_icon)
		line_icon = icon('tiles.dmi', "white")
		line_icon.DrawBox("#000000", 1, 1, 32, 32)
		for(var/x in list(4, 13, 22, 29))
			line_icon.DrawBox("#ffffff", x, 1, x, 32)
	icon = line_icon

/mob/eye
	invisibility = 101
	glide_size = 3

/mob/eye/Login()
	..()
	loc = locate(4, 4, 1)
	client.fps = 60
	spawn(2)
		while(src)
			step(src, EAST)
			sleep(11)
			step(src, WEST)
			sleep(11)
