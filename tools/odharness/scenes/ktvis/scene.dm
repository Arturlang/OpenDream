// A vis_contents item of a KEEP_TOGETHER object is part of its group, as an overlay is (BYOND 516, recorded).
// Each holder has no icon and one white item in its vis_contents:
// 2,2: holder color red, item RESET_COLOR | RESET_ALPHA -> red (the group gets the colour)
// 5,5: holder alpha 128, same item -> white at half alpha over the floor
// 2,5: holder BLEND_ADD, item grey #404040 -> floor + #404040 (Goonstation adds its ambient light this way)
// OD drew the items apart from the group: white, white, and grey over the floor.

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor_b"

/atom/movable/screen
	mouse_opacity = 0

/atom/movable/screen/holder_red
	screen_loc = "2,2"
	appearance_flags = KEEP_TOGETHER
	color = "#ff0000"

/atom/movable/screen/holder_half
	screen_loc = "5,5"
	appearance_flags = KEEP_TOGETHER
	alpha = 128

/atom/movable/screen/holder_add
	screen_loc = "2,5"
	appearance_flags = KEEP_TOGETHER
	blend_mode = BLEND_ADD

/atom/movable/screen/item
	icon = 'tiles.dmi'
	icon_state = "white"
	appearance_flags = RESET_COLOR | RESET_ALPHA

/atom/movable/screen/item_grey
	icon = 'tiles.dmi'
	icon_state = "white"
	color = "#404040"

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(4, 4, 1)
	var/atom/movable/screen/a = new /atom/movable/screen/holder_red
	a.vis_contents += new /atom/movable/screen/item
	var/atom/movable/screen/b = new /atom/movable/screen/holder_half
	b.vis_contents += new /atom/movable/screen/item
	var/atom/movable/screen/c = new /atom/movable/screen/holder_add
	c.vis_contents += new /atom/movable/screen/item_grey
	client.screen += list(a, b, c)
