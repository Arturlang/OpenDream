// BYOND draws a plane's render target image one tile larger than the view on each side. A plane master scaled down
// (TGMC: lower z-levels, 0.965 a level) so shows that margin at the view edge. OD drew only the view, so the edge of
// a scaled plane was black (tour multiz_level2/3, black strips at the screen border).
// Here plane 0 (red floors, every tile of a 9x9 map) has a master scaled 0.5, at CENTER with a relay at 1,1 as TGMC.
// The view is 7x7: the red area must be 4.5 tiles wide (9 x 0.5), not 3.5 (7 x 0.5).

/world
	view = 3
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "red"
	plane = 0

/atom/movable/screen/plane_master
	screen_loc = "CENTER"
	plane = 0
	appearance_flags = PLANE_MASTER
	render_target = "*scaled"

/atom/movable/screen/relay
	screen_loc = "1,1"
	plane = 10
	render_source = "*scaled"

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(5, 5, 1)
	var/atom/movable/screen/plane_master/master = new
	master.transform = matrix(0.5, 0, 0, 0, 0.5, 0)
	client.screen += master
	client.screen += new /atom/movable/screen/relay
	client.screen += new /atom/movable/screen/ruler

// One tile at the bottom left corner, unscaled: the size of a tile on the screen
/atom/movable/screen/ruler
	icon = 'tiles.dmi'
	icon_state = "blue"
	screen_loc = "1,1"
	plane = 20
