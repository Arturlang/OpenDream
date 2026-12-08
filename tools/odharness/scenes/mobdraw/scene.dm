// TGMC mob drawing, copied from the game with its icons (SIDE_MAP, as TGMC's world.dm).
// T64 fireman carry (code/datums/components/riding/riding_mob.dm, riding.dm, carbon/update_icons.dm): a lying rider
// (transform turned 90, pixel_y -6 from update_transform) is buckled to a standing human: pixel_w 0, pixel_z 6,
// dir = the carrier's dir, layer MOB_LAYER; the carrier is ABOVE_MOB_LAYER, OBJ_LAYER facing north.
// The game's steps from the grab to the carry are in carry(). Places below are from (OX, OY), so the map is larger
// than the view and the eye follows the Behemoth as in the game.
// Row y=5: carriers facing S, N, E, W at x=2, 5, 8, 11. A lying human alone at (11,2). Row y=7: a carrier with a
// rider that walks.
// T73 Behemoth carrying an earth pillar (castes/behemoth/abilities_behemoth.dm): the pillar has layer 4.7,
// pixel_y 20, a turned transform, and follows its holder with forceMove() (loc =) in the holder's Moved(), with the
// holder's glide_size. The client's mob is the Behemoth (pixel_x -28.5, 96x96), at (5,2). Verb stroll: 4 steps east
// and 4 back, delay 2.5 ds (glide_size 6.4). -D WALK: it walks all the time (BYOND film). byond.png: BYOND 516.1686
// shot of -D WALK at 700x470 (skin icon-size 32: 1:1).
#define OX 8
#define OY 6

/world
	map_format = SIDE_MAP
	mob = /mob/behemoth
	view = "21x13"
	maxx = 40
	maxy = 25
	maxz = 1
	turf = /turf/floor
	fps = 20

/client
	fps = 60

/turf/floor
	icon = 'floor.dmi'
	icon_state = "floor"

/mob
	appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE

/atom/movable
	appearance_flags = TILE_BOUND|PIXEL_SCALE|LONG_GLIDE

/mob/human
	name = "human"
	icon = 'human.dmi'
	icon_state = "torso_m"
	density = 0
	var/mob/human/rider
	var/mob/human/carrier

/mob/human/New()
	..()
	for(var/part in list("groin_m", "r_leg", "l_leg", "r_foot", "l_foot", "r_arm", "l_arm", "r_hand", "l_hand", "head_m"))
		overlays += image('human.dmi', icon_state = part, layer = FLOAT_LAYER)

/mob/human/var/lying_angle = 0

/// living.dm set_lying_angle() and carbon/update_icons.dm update_transform()
/mob/human/proc/set_lying(angle)
	if(angle == lying_angle)
		return
	var/lying_prev = lying_angle
	lying_angle = angle
	var/matrix/M = matrix(transform)
	M.Turn(angle - lying_prev)
	var/final_pixel_y = pixel_y
	var/final_dir = dir
	if(!angle || !lying_prev)
		final_pixel_y = angle ? -6 : 0
		if(!lying_prev && (dir & (EAST|WEST)))
			final_dir = SOUTH
	animate(src, transform = M, time = (lying_prev == 0 || angle == 0) ? 2 : 0, pixel_y = final_pixel_y, dir = final_dir, easing = (EASE_IN|EASE_OUT), flags = ANIMATION_PARALLEL)

/mob/human/proc/lie_down()
	set_lying(90)

/// The game's steps from an aggressive grab to a fireman carry, R on the tile east of src: living.dm
/// set_pull_offsets() (R faces west: lying_angle 270, pixel_x -12), the pull onto src's tile (reset_pull_offsets()),
/// do_after(), then buckling.dm buckle_mob() (stop_pulling: reset_pull_offsets(); buckled = src; setDir;
/// TRAIT_FLOORED: set_lying_angle(90)) and riding.dm vehicle_mob_buckle(): handle_vehicle_offsets(), layers.
/mob/human/proc/carry(mob/human/R)
	R.dir = WEST
	R.set_lying(270)
	animate(R, pixel_x = -12, pixel_y = 0, time = 3)
	sleep(5)
	R.loc = loc
	animate(R, pixel_x = 0, pixel_y = 0, time = 1)
	sleep(10)
	animate(R, pixel_x = 0, pixel_y = 0, time = 1)
	rider = R
	R.carrier = src
	R.dir = dir
	R.set_lying(90)
	layer = (dir == NORTH) ? 3 : 4.1
	R.layer = 4
	R.dir = dir
	R.pixel_w = 0
	R.pixel_z = 6

/mob/human/Move(newloc, direct)
	. = ..()
	if(. && rider)
		rider.Move(loc, direct)
		rider.dir = dir
		layer = (dir == NORTH) ? 3 : 4.1

/obj/pillar
	name = "pillar"
	icon = 'pillar.dmi'
	icon_state = "earth_pillar"
	layer = 4.7
	pixel_y = 20
	mouse_opacity = 0

/obj/pillar_flash
	icon = 'pillar.dmi'
	icon_state = "pillar_flash"
	alpha = 0
	appearance_flags = TILE_BOUND

/obj/pillar/New()
	..()
	transform = matrix(37, MATRIX_ROTATE)
	var/obj/pillar_flash/F = new
	F.layer = layer + 0.01
	vis_contents += F

/mob/behemoth
	name = "behemoth"
	icon = 'behemoth.dmi'
	icon_state = "Behemoth Running"
	pixel_x = -28.5
	var/obj/pillar/held

/mob/behemoth/Move(newloc, direct)
	. = ..()
	if(. && held)
		held.loc = loc

/mob/behemoth/proc/set_glide(g)
	glide_size = g
	if(held)
		held.glide_size = g

/mob/behemoth/proc/walk_line(n)
	for(var/i in 1 to n)
		set_glide(32 / (2.5 / world.tick_lag))
		step(src, i <= n / 2 ? EAST : WEST)
		sleep(2.5)

/mob/behemoth/verb/stroll()
	set waitfor = FALSE
	walk_line(8)

/mob/behemoth/Login()
	..()
	loc = locate(5 + OX, 2 + OY, 1)
	held = new(loc)
#ifdef WALK
	spawn(10)
		while(client)
			walk_line(8)
#endif

/world/New()
	..()
	var/list/dirs = list(SOUTH, NORTH, EAST, WEST)
	for(var/i in 1 to 4)
		var/mob/human/C = new(locate(3 * i - 1 + OX, 5 + OY, 1))
		C.dir = dirs[i]
		var/mob/human/R = new(locate(3 * i + OX, 5 + OY, 1))
		R.lie_down()
		spawn(5)
			C.carry(R)
	var/mob/human/alone = new(locate(11 + OX, 2 + OY, 1))
	alone.lie_down()
	// A carrier that walks with its rider: 3 tiles east and back, then 2 north and back, delay 3 ds
	var/mob/human/W = new(locate(2 + OX, 7 + OY, 1))
	W.name = "carrier"
	W.dir = EAST
	var/mob/human/WR = new(locate(3 + OX, 7 + OY, 1))
	WR.name = "rider"
	WR.lie_down()
	spawn(5)
		W.carry(WR)
		while(TRUE)
			for(var/d in list(EAST, EAST, EAST, WEST, WEST, WEST, NORTH, NORTH, SOUTH, SOUTH))
				W.glide_size = 32 / (3 / world.tick_lag)
				WR.glide_size = W.glide_size
				step(W, d)
				sleep(3)
			sleep(5)
