// T53: TGMC's xeno "Toggle Seethrough" (datum/component/seethrough_mob), the same steps. The mob (a red square on a
// white floor at 3,3; view 2) gets render_target "*transparent_bigmob1", so it is not drawn itself. A plain
// /atom/movable in its vis_contents (KEEP_APART|RESET_ALPHA, VIS_INHERIT_ID|PLANE|LAYER) draws that render target.
// The owner's client has an /image of that atom (override, plane -2) whose alpha is animated to 170: the owner sees
// the mob at 2/3 alpha, pink on white. -D NO_IMAGE: no image, the mob is drawn whole (red). -D HIDE_PLANE: plane -2
// hidden by its plane master.

/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1
	turf = /turf/floor
	mob = /mob/big
	icon_size = 32

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = -6 // FLOOR_PLANE

/mob/big
	icon = 'tiles.dmi'
	icon_state = "mob"
	plane = -4 // GAME_PLANE: drawn before the image on plane -2 needs its render target

/mob/big/Login()
	..()
	loc = locate(3, 3, 1)
	spawn(5)
		var/atom/movable/source = new
		source.appearance_flags |= (KEEP_APART | RESET_ALPHA)
		source.vis_flags |= (VIS_INHERIT_ID | VIS_INHERIT_PLANE | VIS_INHERIT_LAYER)
		source.render_source = "*transparent_bigmob1"
		source.name = "seethrough"
		render_target = "*transparent_bigmob1"
		vis_contents += source
#ifndef NO_IMAGE
		var/image/trick = new(source)
		trick.loc = source
		trick.override = TRUE
		trick.pixel_x = 0
		trick.pixel_y = 0
		trick.plane = -2
		client.images += trick
		animate(trick, alpha = 170, time = 5)
#endif

#ifdef HIDE_PLANE
// Is the image drawn on its own plane (-2)? A plane master there with alpha 0 hides that plane.
/obj/pm_seethrough
	appearance_flags = PLANE_MASTER
	plane = -2
	screen_loc = "1,1"
	alpha = 0

/mob/big/Login()
	..()
	client.screen += new /obj/pm_seethrough
#endif
