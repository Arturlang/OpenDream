// /tg/ (G14): the overlay lighting plane (21, render_target) is relayed DOWN to the turf lighting plane (12), with
// tg's color matrix and BLEND_MULTIPLY. OD drew planes from low to high, so plane 12 read the texture of "*ol" before
// plane 21 drew it in that frame. The pool gives each render target a texture per frame in order of rent; when a
// render target of a lower plane comes or goes, "*ol" gets the texture another plane filled last frame. Here that
// is the opaque white "*mask": the whole view went 40 % darker for one frame (tg: when new tiles came in sight).
// Every tick the empty plane 5 gets or loses its render_target "*early".

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	fps = 20
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/atom/movable/screen
	screen_loc = "CENTER"
	mouse_opacity = 0

/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER

/atom/movable/screen/plane_master/early
	plane = 5
	render_target = "*early"

/atom/movable/screen/plane_master/turf_light
	plane = 12
	blend_mode = BLEND_MULTIPLY

/atom/movable/screen/plane_master/overlay_light
	plane = 21
	render_target = "*ol"

/atom/movable/screen/plane_master/mask
	plane = 23
	render_target = "*mask"

// Opaque white over the whole view
/atom/movable/screen/white
	icon = 'tiles.dmi'
	icon_state = "floor"
	screen_loc = "SOUTHWEST to NORTHEAST"
	color = list(0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,1, 1,1,1,0)

/atom/movable/screen/white/backdrop
	plane = 12

/atom/movable/screen/white/mask
	plane = 23

// tg's relay of the overlay lighting plate to the turf lighting plate
/atom/movable/screen/relay
	plane = 12
	layer = 2
	render_source = "*ol"
	blend_mode = BLEND_MULTIPLY
	color = list(-1,-1,-1,0, -1,-1,-1,0, -1,-1,-1,0, 0,0,0,0.4, 1,1,1,0)

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/player/Login()
	..()
	loc = locate(4, 4, 1)
	client.screen += list(new /atom/movable/screen/plane_master/turf_light, new /atom/movable/screen/plane_master/overlay_light,
		new /atom/movable/screen/plane_master/mask, new /atom/movable/screen/white/backdrop,
		new /atom/movable/screen/white/mask, new /atom/movable/screen/relay)
	var/atom/movable/screen/plane_master/early/early = new
	client.screen += early
	spawn(0)
		while(client)
			sleep(1)
			early.render_target = early.render_target ? null : "*early"
