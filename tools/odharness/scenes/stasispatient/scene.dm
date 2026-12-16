// /tg/ stasis patient: a KEEP_TOGETHER human (tg's body part and scrubs icons as overlays) with tg's
// "stasis_status_ripple" (ripple, WAVE_BOUNDED). Still frames of tg's loop (radius 32t, size 2 - 2t) so both engines
// can be shot at one time. Case "stasispatient".
// Top row (y 8): standing, t 0.25, 0.5, 0.75; a plain one at 1,8 (no filter).
// Middle row (y 5): lying on a running bed (tg: turn 90 or 270, pixel_y -6, layer 3.8, the glow in vis_contents)
//   for bed dir south, east, north, west, t 0.375.
// Bottom row (y 2): size 4 radius 20 (rings easy to see): KEEP_TOGETHER at 1,2; no KEEP_TOGETHER at 4,2; lying at 7,2;
//   a plain body (no filter) at 10,2.
// -D ANIM: tg's animate loop on every filtered human.
#define BELOW_OBJ_LAYER 2.9
#define LYING_MOB_LAYER 3.8

/world
	view = "12x9"
	maxx = 12
	maxy = 9
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye
	fps = 20

/client
	fps = 60

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	invisibility = 101

/obj/vis
	mouse_opacity = 0
	vis_flags = VIS_INHERIT_DIR

/obj/bed
	icon = 'stasis.dmi'
	icon_state = "stasis"
	layer = BELOW_OBJ_LAYER

/obj/bed/New(loc, d)
	..()
	dir = d
	var/obj/vis/V = new
	V.icon = icon
	V.icon_state = "stasis_on"
	V.layer = BELOW_OBJ_LAYER
	V.plane = plane
	V.dir = dir
	vis_contents += V

/mob/patient
	icon = 'bodyparts_greyscale.dmi'
	icon_state = ""
	appearance_flags = KEEP_TOGETHER | TILE_BOUND | PIXEL_SCALE | LONG_GLIDE

/mob/patient/New(loc, kt = TRUE)
	..()
	if(!kt)
		appearance_flags = TILE_BOUND | PIXEL_SCALE | LONG_GLIDE
	var/skin = "#e8b59b"
	for(var/part in list("human_chest_m", "human_r_leg", "human_l_leg", "human_r_arm", "human_l_arm", "human_r_hand", "human_l_hand", "human_head_m"))
		var/image/I = image('bodyparts_greyscale.dmi', part, layer = FLOAT_LAYER - 1)
		I.color = skin
		overlays += I
	overlays += image('medical.dmi', "scrubsblue", layer = FLOAT_LAYER)

/mob/patient/proc/ripple(t)
	filters = list(filter(type = "ripple", flags = WAVE_BOUNDED, radius = 32 * t, size = 2 - 2 * t))
#ifdef ANIM
	var/F = filters[1]
	animate(F, radius = 0, time = 2, size = 2, easing = JUMP_EASING, loop = -1, flags = ANIMATION_PARALLEL)
	animate(radius = 32, time = 15, size = 0)
#endif

/mob/patient/proc/lie(angle)
	transform = turn(matrix(), angle)
	pixel_y = -6
	layer = LYING_MOB_LAYER

/mob/eye/Login()
	..()
	loc = locate(6, 5, 1)
	var/mob/patient/P = new(locate(1, 8, 1))
	P.name = "plain"
	var/list/ts = list(0.25, 0.5, 0.75)
	for(var/i in 1 to 3)
		P = new(locate(1 + 3 * i, 8, 1))
		P.name = "stand[i]"
		P.ripple(ts[i])
	var/list/dirs = list(SOUTH, EAST, NORTH, WEST)
	for(var/i in 1 to 4)
		var/d = dirs[i]
		new /obj/bed(locate(1 + 3 * (i - 1), 5, 1), d)
		P = new(locate(1 + 3 * (i - 1), 5, 1))
		P.name = "bed[d]"
		P.lie(d & NORTHEAST ? 270 : 90)
		P.ripple(0.375)
	P = new(locate(1, 2, 1))
	P.name = "bigkt"
	P.filters = filter(type = "ripple", flags = WAVE_BOUNDED, radius = 20, size = 4)
	P = new(locate(4, 2, 1), FALSE)
	P.name = "bigplain"
	P.filters = filter(type = "ripple", flags = WAVE_BOUNDED, radius = 20, size = 4)
	P = new(locate(7, 2, 1))
	P.name = "biglying"
	P.lie(90)
	P.filters = filter(type = "ripple", flags = WAVE_BOUNDED, radius = 20, size = 4)
	P = new(locate(10, 2, 1))
	P.name = "plain2"
