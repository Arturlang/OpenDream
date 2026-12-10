// TG-15 (Bubberstation drake borg: no walk animation). A DMI state with "movement = 1" is the moving version of the
// state of the same name: BYOND draws it while the atom glides between tiles. OD dropped it (DMIParser kept the
// first state of a name), so the walk cycle never showed.
// move.dmi: body red, its movement state green/blue (2 frames); ovl yellow, its movement state cyan (an overlay
// 32 px east of the mob). first.dmi: the movement state (white) comes before the normal one (magenta): the obj
// that never moves must be magenta.
// The mob steps east and west: a step, 0.2 s of glide (glide_size 8 at 20 fps), 0.4 s at rest.

/world
	view = 3
	maxx = 12
	maxy = 12
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/walker

/client
	fps = 60

/turf/floor
	icon = 'move.dmi'
	icon_state = "floor"

/obj/first
	icon = 'first.dmi'
	icon_state = "s"

/mob/walker
	icon = 'move.dmi'
	icon_state = "body"

/mob/walker/New()
	..()
	var/image/I = image('move.dmi', icon_state = "ovl")
	I.pixel_x = 32
	overlays += I

/mob/walker/Login()
	..()
	loc = locate(5, 6, 1)
	new /obj/first(locate(5, 7, 1))
	spawn(5)
		walk_loop()

/mob/walker/proc/walk_loop()
	var/d = EAST
	while(client)
		glide_size = 8
		step(src, d)
		d = (d == EAST) ? WEST : EAST
		sleep(6)
