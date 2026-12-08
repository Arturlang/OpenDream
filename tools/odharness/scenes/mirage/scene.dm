// T50 TGMC Hunter's Mirage, copied from the game (code/modules/mob/illusion.dm, castes/hunter/abilities_hunter.dm,
// game/atoms/atom_movable.dm). A carbon mob blocks emissives with EMISSIVE_BLOCK_UNIQUE: render_target = ref(src)
// (no "*": the mob is still drawn) and an overlay on the emissive plane with render_source = ref(src). An illusion
// copies the Hunter's appearance and vis_contents, sets render_target = null, then each second (SSprocessing)
// copies the appearance again: so it gets the Hunter's render_target back. xeno.dmi: each dir a half of the tile in
// its own colour (S bottom red, N top green, E right blue, W left yellow).
// The Hunter faces SOUTH at (2,4). Illusions at (4,4) WEST, (6,4) EAST, (8,4) NORTH, made 0.5 s after login; each
// copies the Hunter's appearance every second. (5,2): an object with render_source = the Hunter's ref.
// -D WALK: the illusions also walk 2 tiles down and back (as their AI does), facing their way.
#define EMISSIVE_PLANE 13

/world
	view = "9x5"
	maxx = 9
	maxy = 5
	maxz = 1
	turf = /turf/floor
	fps = 20

/client
	fps = 60

/turf/floor
	icon = 'xeno.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/obj/plane_master/emissive
	screen_loc = "CENTER"
	plane = EMISSIVE_PLANE
	appearance_flags = PLANE_MASTER
	render_target = "*emissive"

/obj/em_block
	plane = EMISSIVE_PLANE
	appearance_flags = KEEP_APART|RESET_COLOR|RESET_TRANSFORM
	color = "#000000"

/mob/xeno
	icon = 'xeno.dmi'
	icon_state = "xeno"
	invisibility = 0
	layer = 4
	appearance_flags = TILE_BOUND|PIXEL_SCALE|KEEP_TOGETHER|LONG_GLIDE

/mob/xeno/hunter
	name = "Hunter"

/mob/xeno/hunter/New()
	..()
	render_target = ref(src)
	var/obj/em_block/E = new
	E.render_source = ref(src)
	overlays += E

/mob/illusion
	density = 0
	layer = 3.9
	invisibility = 0
	var/mob/original_mob
	var/copied = 0

/mob/illusion/New(loc, mob/copy_mob)
	..()
	original_mob = copy_mob
	appearance = original_mob.appearance
	vis_contents = original_mob.vis_contents
	render_target = null
	dir = original_mob.dir
	spawn(0)
		while(original_mob)
			sleep(10)
			appearance = original_mob.appearance
			vis_contents = original_mob.vis_contents
			if(!copied++)
				world.log << "COPIED [render_target == ref(original_mob)]"

/obj/viewer
	layer = 4

var/mob/xeno/hunter/hunter

// TGMC /obj/effect/temp_visual/after_image (temporary_visuals/miscellaneous.dm); alpha 255 and no fade-out here,
// so the dir can be read in a shot
/obj/effect/after_image
	layer = 3
	alpha = 255
	density = FALSE
	mouse_opacity = 0

/obj/effect/after_image/New(loc, atom/owner)
	..()
	var/mutable_appearance/after_image = new()
	after_image.appearance = owner.appearance
	after_image.render_target = null
	after_image.density = initial(density)
	after_image.alpha = initial(alpha)
	after_image.appearance_flags = RESET_COLOR|RESET_ALPHA|PASS_MOUSE
	after_image.mouse_opacity = 0
	after_image.layer = 3
	after_image.dir = owner.dir
	after_image.pixel_x = owner.pixel_x
	after_image.pixel_y = owner.pixel_y
	appearance = after_image

/world/New()
	..()
	hunter = new(locate(2, 4, 1))
	hunter.dir = SOUTH
	var/obj/viewer/V = new(locate(5, 2, 1))
	V.render_source = ref(hunter)
	spawn(5)
		var/list/at = list(list(4, WEST), list(6, EAST), list(8, NORTH))
		for(var/list/L in at)
			var/mob/illusion/I = new(hunter.loc, hunter)
			I.loc = locate(L[1], 4, 1)
			I.dir = L[2]
#ifdef WALK
			spawn(20)
				var/x0 = I.x
				while(TRUE)
					for(var/d in list(SOUTH, SOUTH, NORTH, NORTH))
						step(I, d)
						sleep(3)
					I.dir = (x0 == 4) ? WEST : (x0 == 6 ? EAST : NORTH)
					sleep(10)
#endif
		world.log << "ILLUSIONS MADE"
#ifndef WALK
		// T80: an after-image (Hunter pounce) of each, 2 tiles below it, with its owner's dir
		for(var/mob/M in world)
			if(M.y == 4)
				new /obj/effect/after_image(locate(M.x, 2, 1), M)
		world.log << "AFTERIMAGES MADE"
#endif

/mob/Login()
	..()
	loc = locate(5, 3, 1)
	client.screen += new /obj/plane_master/emissive
