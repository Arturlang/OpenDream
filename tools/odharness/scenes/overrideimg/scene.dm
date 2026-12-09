// TG-8 (/tg/: dead in the body, humans not seen). tg shows a knocked out or dead mob each human as
// image('effects.dmi', human, "static") with override = TRUE and no plane or layer: FLOAT_PLANE, FLOAT_LAYER.
// BYOND takes them from the atom: the image is drawn on the human's plane and layer.
// Here all is on plane -4, whose master has render_target "*game", drawn by a relay on plane 20 (tg's render
// plates): plane 0 is under the relay, so not seen. 2,4: blue human (layer 4) on a red crate (layer 3), with a
// yellow override image -> yellow. 4,4: the viewer (green). 6,4: blue human, no image -> blue.
// OD put the image on plane 0 and layer 0: 2,4 red.

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/me

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = -4

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "crate"
	plane = -4
	layer = 3

/mob
	plane = -4

/mob/human
	icon = 'tiles.dmi'
	icon_state = "human"

/mob/me
	icon = 'tiles.dmi'
	icon_state = "me"

/atom/movable/screen
	mouse_opacity = 0

/atom/movable/screen/pm
	screen_loc = "1,1"
	plane = -4
	appearance_flags = PLANE_MASTER
	render_target = "*game"

/atom/movable/screen/relay
	screen_loc = "1,1"
	plane = 20
	render_source = "*game"

/world/New()
	..()
	new /obj/crate(locate(2, 4, 1))
	new /mob/human(locate(2, 4, 1))
	new /mob/human(locate(6, 4, 1))

/mob/me/Login()
	..()
	loc = locate(4, 4, 1)
	client.screen += list(new /atom/movable/screen/pm, new /atom/movable/screen/relay)
	var/mob/human/H = locate() in locate(2, 4, 1)
	var/image/I = image('tiles.dmi', H, "static")
	I.override = TRUE
	client.images += I
