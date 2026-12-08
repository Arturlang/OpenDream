// T62 (TGMC: a camera tablet makes the whole screen black): a second map control has its own plane masters with the
// same render_target names as the main map's. TGMC's camera console and tablet do so (plane_master_group/popup: a
// copy of each plane master, its relays at "<map>:1,1"). OD kept one table of render targets for all maps in a frame:
// the main map then drew its planes into the second map's small targets. Main map: green floor through the plane
// master "*game" and its relay. Map "map2": a red 3x3 square through its own "*game" and relay.
// The camera's view: one screen object at map2:2,2 has the turfs 1,1 to 2,2 in its vis_contents. BYOND keeps their
// places to each other: the blue turf 2,2 shows at map2 tile 3,3, green turfs at 2,2, 3,2 and 2,3.

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = 1

/turf/floor/blue
	icon_state = "mob"

/atom/movable/screen
	mouse_opacity = 0

/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER
	plane = 1
	render_target = "*game"
	screen_loc = "CENTER"

/atom/movable/screen/relay
	plane = 10
	render_source = "*game"
	screen_loc = "1,1"

/atom/movable/screen/fill
	icon = 'tiles.dmi'
	icon_state = "fill"
	plane = 1
	layer = 1
	screen_loc = "map2:1,1 to 3,3"

/atom/movable/screen/camera
	plane = 1
	screen_loc = "map2:2,2"

/world/New()
	..()
	new /turf/floor/blue(locate(2, 2, 1))

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"
	plane = 1

/mob/player/Login()
	..()
	loc = locate(4, 4, 1)
	client.fps = 60
	client.screen += list(new /atom/movable/screen/plane_master, new /atom/movable/screen/relay)
	var/atom/movable/screen/plane_master/pm = new
	pm.screen_loc = "map2:CENTER"
	var/atom/movable/screen/relay/r = new
	r.screen_loc = "map2:1,1"
	var/atom/movable/screen/camera/cam = new
	cam.vis_contents += block(locate(1, 1, 1), locate(2, 2, 1))
	client.screen += list(pm, r, new /atom/movable/screen/fill, cam)
