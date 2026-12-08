// MISC-31: TGMC Ravager rage (castes/ravager/abilities_ravager.dm): radial_blur_filter(0.07) on the game plane
// masters, animated to size 0.12 and back (loop). Here the size stays (0.07; -D SIZE12: 0.12) so a shot can be
// measured. White 4x4 dots on the plane at 64, 128, 256, 352 px right of the view centre and 128 px above it; the
// blur draws each into a streak along the line to the centre.
/world
	view = "25x15"
	maxx = 25
	maxy = 15
	maxz = 1
	turf = /turf/floor
	fps = 20

/client
	fps = 60

/turf/floor
	icon = 'body.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/atom/movable/screen/game
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"
	plane = 0

/atom/movable/screen/game/New()
	..()
#ifdef SIZE12
	filters = filter(type = "radial_blur", size = 0.12)
#else
	filters = filter(type = "radial_blur", size = 0.07)
#endif

/obj/dot
	icon = 'dot.dmi'
	icon_state = "dot"
	layer = 5

/mob/Login()
	..()
	loc = locate(13, 8, 1)
	client.screen += new /atom/movable/screen/game
	// The view centre is the middle of tile (13,8): its pixel (16,16)
	for(var/list/at in list(list(64, 0), list(128, 0), list(256, 0), list(352, 0), list(0, 128)))
		var/dx = at[1] + 16 - 2
		var/dy = at[2] + 16 - 2
		var/obj/dot/d = new(locate(13 + round(dx / 32), 8 + round(dy / 32), 1))
		d.pixel_x = dx % 32
		d.pixel_y = dy % 32
