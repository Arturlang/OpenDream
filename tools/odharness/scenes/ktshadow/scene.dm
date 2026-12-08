// TGMC's jump (T36): drop_shadow(color "#03020781", size 0.9 to 4, y -1 to -16) on a human, which is KEEP_TOGETHER
// (with PIXEL_SCALE), lifted by pixel_z. Here on a dark grey floor, fixed values (size 2, y -8, pixel_z 8):
// 3,6: KEEP_TOGETHER square with an overlay; 7,6: the same, not KEEP_TOGETHER; 3,3 and 7,3: size 4, y -16.

/world
	view = 5
	maxx = 11
	maxy = 11
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'sq.dmi'
	icon_state = "white"
	color = "#404848"

/obj/c
	icon = 'sq.dmi'
	icon_state = "sq"

/mob/eye
	invisibility = 101

/mob/eye/proc/put(x, y, kt, size, dy)
	var/obj/c/o = new(locate(x, y, 1))
	if(kt)
		o.appearance_flags = KEEP_TOGETHER | PIXEL_SCALE
	var/mutable_appearance/ov = new()
	ov.icon = 'sq.dmi'
	ov.icon_state = "sq"
	ov.color = "#c0c0c0"
	ov.transform = matrix(0.5, 0, 0, 0, 0.5, 6)
	o.overlays += ov
	o.pixel_z = 8
	o.filters += filter(type = "drop_shadow", size = size, y = dy, color = "#03020781")

/mob/eye/Login()
	..()
	loc = locate(6, 6, 1)
	put(3, 6, TRUE, 2, -8)
	put(7, 6, FALSE, 2, -8)
	put(3, 3, TRUE, 4, -16)
	put(7, 3, FALSE, 4, -16)
