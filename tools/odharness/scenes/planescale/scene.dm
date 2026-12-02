// TGMC scales the plane masters of lower z-levels (0.965 a level) for depth. Each plane draws into a render
// target that a relay shows; BYOND's render target image carries the master's transform, so the relay shows the
// plane scaled about the view centre. OD drew the image unscaled.
// Here plane 0 has a master scaled 0.5 and a relay; the red square on it must come out half size, half way to
// the centre. The green square (same tile) and the blue one (centre tile) are on plane -1 with no master.

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = -1

/obj/mark
	icon = 'tiles.dmi'
	plane = -1

/obj/mark/green
	icon_state = "green"

/obj/mark/blue
	icon_state = "blue"

/obj/mark/red
	icon_state = "red"
	plane = 0

/atom/movable/screen/plane_master
	screen_loc = "CENTER"
	plane = 0
	appearance_flags = PLANE_MASTER
	render_target = "*scaled"

// As TGMC: masters at CENTER, relays at 1,1
/atom/movable/screen/relay
	screen_loc = "1,1"
	plane = 10
	render_source = "*scaled"

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(4, 4, 1)
	new /obj/mark/blue(loc)
	new /obj/mark/green(locate(2, 2, 1))
	new /obj/mark/red(locate(2, 2, 1))
	var/atom/movable/screen/plane_master/master = new
	master.transform = matrix(0.5, 0, 0, 0, 0.5, 0)
	client.screen += master
	client.screen += new /atom/movable/screen/relay
