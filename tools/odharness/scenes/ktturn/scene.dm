// A KEEP_TOGETHER object turns about its main icon, also in the mouse map. TGMC humans are KEEP_TOGETHER and lie
// down with a 90 degree transform; an overlay far from the icon makes the group's texture larger than the icon
// and not centred on it. OD turned the click area about the centre of that texture, so a lying human had its
// click area tiles away. "turned" is at (2,4), "plain" (no transform) at (6,4); the bar is 4 px wide, 20 long.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/obj/body
	icon = 'arrow.dmi'
	icon_state = "arrow"
	appearance_flags = KEEP_TOGETHER

/obj/body/New()
	..()
	var/mutable_appearance/far = new
	far.icon = 'arrow.dmi'
	far.icon_state = "dot"
	far.pixel_x = 96
	far.pixel_y = 64
	overlays += far

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	var/obj/body/turned = new(locate(2, 4, 1))
	turned.name = "turned"
	turned.transform = turn(matrix(), 90)
	var/obj/body/plain = new(locate(6, 4, 1))
	plain.name = "plain"
