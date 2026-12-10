// TG-50: /tg/ spraycan paints a light fixture with color_transition_filter(): a colour filter in HSL space. The
// filter's pass set the colour shader's colorSpace to HSL; OD's plain colour-matrix pass (atom.color = matrix,
// /tg/ lighting objects) never set it, so after the spray every colour-matrix sprite drawn was read as HSL: the
// lighting round the light broke (purple and red smears on each lit tile).
// (3,5): green tile with tg's color_transition_filter("#ff0000", "always") (HSL space).
// (5,5): white tile with a colour matrix, made 1 s after the join (its colour pass comes after the filter's).
// (7,5): white tile with another colour matrix from the start. Verb "recolor" sets new matrices on both.
#define SATURATION_OVERRIDE "always"

/world
	view = 4
	fps = 20
	mob = /mob/viewer
	maxx = 9
	maxy = 9
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/obj/painted
	icon = 'tiles.dmi'
	icon_state = "green"

/obj/matrixed
	icon = 'tiles.dmi'
	icon_state = "white"

/proc/color_transition_filter(new_color, saturation_behavior)
	new_color = rgb2num(new_color, COLORSPACE_HSL)
	var/hue = new_color[1] / 360
	var/saturation = new_color[2] / 100
	var/added_saturation = 0
	var/deducted_light = 0
	if (saturation_behavior == SATURATION_OVERRIDE)
		added_saturation = saturation * 0.75
		deducted_light = saturation * 0.5
		saturation = min(saturation, 1 - added_saturation)
	return filter(type = "color", color = list(0, 0, 0, 0, saturation, 0, 0, 0, 1 - deducted_light, hue, added_saturation, 0), space = FILTER_COLOR_HSL)

/mob/viewer
	icon = null

/mob/viewer/Login()
	..()
	loc = locate(5, 5, 1)
	var/obj/painted/P = new(locate(3, 5, 1))
	P.filters += color_transition_filter("#ff0000", SATURATION_OVERRIDE)
	var/obj/matrixed/M2 = new(locate(7, 5, 1))
	M2.color = list(0.25, 0, 0, 0, 0.75, 0, 0, 0, 0.5)
	spawn(10)
		var/obj/matrixed/M = new(locate(5, 5, 1))
		M.name = "late"
		M.color = list(0.5, 0, 0, 0, 0.25, 0, 0, 0, 0.75)

/mob/viewer/verb/recolor()
	for(var/obj/matrixed/M in world)
		M.color = list(0, 0, 0.6, 0, 0.6, 0, 0.6, 0, 0)
	world.log << "recolor"
