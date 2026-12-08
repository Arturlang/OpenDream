// T71 (TGMC Queen screech): create_shriekwave() makes /obj/effect/temp_visual/shockwave objects on
// GRAVITY_PULSE_PLANE; that plane master (BLEND_ADD, render_target "*GRAVPULSE") is the map of a displacement filter
// (size 10) on the game plane. shockwave.dmi is TGMC's, scaled 1024 -> 256 px (so the scale here is 4x the game's).
// Map: the floor grid lines are 32 px apart, a shift shows as bent lines.
// Left (5,8): a still shockwave at radius 6 (as the game's animate() end for WORLD_VIEW_NUM*2 = 14 is larger).
// Right, flat colour squares 64x64 on the map plane: (17,11) red 255 (x +), (20,11) red 192 (x half), (17,5) green 255
// (y +), (20,5) red 0 (x -). The shift of the grid lines under them gives the formula.
// Verb screech: three bursts of TGMC's animated shockwaves at the centre, as shriek_burst().
#define GRAV_PLANE -12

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

/atom/movable/screen
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"

/atom/movable/screen/game
	plane = 0

/atom/movable/screen/game/New()
	..()
	filters = filter(type = "displace", render_source = "*GRAVPULSE", size = 10)

/atom/movable/screen/grav
	plane = GRAV_PLANE
	appearance_flags = PLANE_MASTER|NO_CLIENT_COLOR
	blend_mode = BLEND_ADD
	render_target = "*GRAVPULSE"

/obj/disp
	icon = 'disp.dmi'
	plane = GRAV_PLANE

/obj/shockwave
	icon = 'shockwave.dmi'
	icon_state = "shockwave"
	plane = GRAV_PLANE
	pixel_x = -112
	pixel_y = -112

// miscellaneous.dm /obj/effect/temp_visual/shockwave/Initialize, with 256 px in place of 1024
/obj/shockwave/proc/burst(radius, speed_rate = 0.5, easing_type = QUAD_EASING|EASE_OUT)
	transform = matrix().Scale(32 / 256, 32 / 256)
	animate(src, time = 1/2 * radius * speed_rate, transform = matrix().Scale((32 / 256) * radius * 1.5, (32 / 256) * radius * 1.5), easing = easing_type)
	spawn(0.5 * radius * speed_rate)
		del src

/mob/Login()
	..()
	loc = locate(13, 8, 1)
	client.screen += new /atom/movable/screen/game
	client.screen += new /atom/movable/screen/grav
	var/obj/shockwave/still = new(locate(5, 8, 1))
	still.transform = matrix().Scale((32 / 256) * 6 * 1.5, (32 / 256) * 6 * 1.5)
	// MISC-31: moves of 1 and 0.5 px at (11,3) and (14,3); moves that read outside the map at its left (1,14),
	// right (24,8) and top (13,14) edges
	var/list/squares = list(list("xplus", 17, 11), list("xhalf", 20, 11), list("yplus", 17, 5), list("xminus", 20, 5),
		list("xone", 11, 3), list("xhalfpx", 14, 3), list("xplus", 1, 14), list("xminus", 24, 8), list("yminus", 13, 14))
	for(var/list/s in squares)
		var/obj/disp/d = new(locate(s[2], s[3], 1))
		d.icon_state = s[1]

/mob/verb/screech()
	set waitfor = FALSE
	for(var/diff in list(0, -2, -4))
		for(var/i in 1 to 3)
			var/obj/shockwave/s = new(locate(13, 8, 1))
			s.burst(14 + diff)
			sleep(2)
		sleep(2)
