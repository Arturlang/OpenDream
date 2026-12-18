// CLICK-31 (TGMC: "can't click on xenos, gives you floor"). Xenos as TGMC's: drone.dmi (64x64), pixel_x -12,
// KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE, a wound vis_obj in vis_contents as TGMC's xeno_wounds
// (mouse_opacity 0, VIS_INHERIT_DIR|VIS_INHERIT_ID|VIS_INHERIT_PLANE, no wound: no icon state). Player at 5,8,
// view 5 (352 px).
//   xenoA at 8,8: as TGMC; xenoB at 7,5: no vis_contents; xenoC at 9,5: vis_contents, not KEEP_TOGETHER
/world
	view = 5
	maxx = 15
	maxy = 15
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/player/Login()
	..()
	loc = locate(5, 8, 1)
	client.fps = 60

/obj/wound
	name = "wound"
	icon = 'tiles.dmi'
	icon_state = null
	mouse_opacity = 0
	vis_flags = VIS_INHERIT_DIR | VIS_INHERIT_ID | VIS_INHERIT_PLANE

/mob/xeno
	icon = 'drone.dmi'
	icon_state = "Drone Walking"
	pixel_x = -12
	appearance_flags = TILE_BOUND | PIXEL_SCALE | KEEP_TOGETHER | LONG_GLIDE

/world/New()
	..()
	var/mob/xeno/A = new(locate(8, 8, 1))
	A.name = "xenoA"
	A.vis_contents += new /obj/wound
	var/mob/xeno/B = new(locate(7, 5, 1))
	B.name = "xenoB"
	var/mob/xeno/C = new(locate(9, 5, 1))
	C.name = "xenoC"
	C.appearance_flags = TILE_BOUND | PIXEL_SCALE | LONG_GLIDE
	C.vis_contents += new /obj/wound
	// TGMC carbons (EMISSIVE_BLOCK_UNIQUE): render_target = ref(src), an emissive blocker overlay drawing it
	var/mob/xeno/D = new(locate(3, 5, 1))
	D.name = "xenoD"
	D.render_target = "\ref[D]"
	D.vis_contents += new /obj/wound
	var/obj/emblock/E = new
	E.render_source = D.render_target
	D.overlays += E

/obj/emblock
	name = "emissive blocker"
	plane = 13
	layer = FLOAT_LAYER
	mouse_opacity = 0
	color = "#000000"
	appearance_flags = KEEP_APART | KEEP_TOGETHER | RESET_COLOR | RESET_TRANSFORM
