// Engine light effects (wave 1): bloom, animated lights, a moving light's shadow during a glide. One light plane (10)
// multiplies the game; it holds a black backdrop, the static light (od_light_plane) and the moving lights (Dynamic).
// The viewer stands at 12,12 (view 15x15: 5..19 both ways).
//  - bright: a static lamp at 8,16, range 3, power 2 (over 1: the core is full white);
//  - pulse: a static lamp at 17,16, range 2.5, orange, animated "pulse" (od_light_anim);
//  - dark room: x 15..19, y 5..9, walls on x 14 and y 10; no light reaches it;
//  - carrier: a mob at 6,8 with a moving light (range 6), a pillar wall at 8,9 casts its shadow north-east.
// -D NOANIM: no od_light_anim call (a build before it: the golden picture).
// Verbs: go(dir) the carrier one step (a slow glide), put(x, y), anim(kind) the pulse lamp's animation again.

#define LIGHTING_PLANE 10

/world
	maxx = 30
	maxy = 24
	maxz = 1
	fps = 20
	view = 7
	turf = /turf/floor
	mob = /mob/viewer

// Frames are counted: draw at 60, not at world.fps
/client
	fps = 60

/turf/floor
	icon = 'light.dmi'
	icon_state = "floor"

/turf/wall
	icon = 'light.dmi'
	icon_state = "wall"
	opacity = 1
	density = 1

/obj/lamp
	icon = 'light.dmi'
	icon_state = "lamp"

/obj/flashlight

/mob/carrier
	icon = 'light.dmi'
	icon_state = "lamp"
	layer = 5
	glide_size = 2

/mob/viewer
	invisibility = 101
	see_invisible = 25

/atom/movable/screen
	screen_loc = "CENTER"

/atom/movable/screen/lighting
	appearance_flags = PLANE_MASTER
	plane = LIGHTING_PLANE
	blend_mode = BLEND_MULTIPLY

/atom/movable/screen/backdrop
	icon = 'light.dmi'
	icon_state = "white"
	screen_loc = "WEST,SOUTH to EAST,NORTH"
	plane = LIGHTING_PLANE
	layer = BACKGROUND_LAYER + 1
	color = "#000000"

var/obj/lamp/bright
var/obj/lamp/pulse
var/obj/flashlight/torch
var/mob/carrier/carrier

/world/New()
	..()
	for(var/y in 5 to 10)
		new /turf/wall(locate(14, y, 1))
	for(var/x in 15 to 19)
		new /turf/wall(locate(x, 10, 1))
	new /turf/wall(locate(8, 9, 1))
	od_light_plane(LIGHTING_PLANE, 0.01)
	od_light_plane(LIGHTING_PLANE, 0.02, 0, null, 1)
	bright = new(locate(8, 16, 1))
	od_set_light(bright, 3, 2, "#FFFFFF")
	pulse = new(locate(17, 16, 1))
	od_set_light(pulse, 2.5, 1, "#FFA040")
#ifndef NOANIM
	od_light_anim(pulse, "pulse", 1, 0.8)
#endif
	carrier = new(locate(6, 8, 1))
	carrier.dir = EAST
	torch = new(carrier)
	od_set_light(torch, 6, 1, "#FFFFFF", 1, 360, NORTH, 0, 0, null, carrier, 1, 0, 0, 1)

/mob/viewer/Login()
	..()
	loc = locate(12, 12, 1)
	client.screen += new /atom/movable/screen/lighting
	client.screen += new /atom/movable/screen/backdrop

/mob/verb/go(d as num)
	step(carrier, d)

/mob/verb/put(x as num, y as num)
	carrier.loc = locate(x, y, 1)

// The carrier's own static light (no Turf: it follows the carrier, as a lit mob's) on or off; its moving light off
/mob/verb/lit(on as num)
	od_set_light(torch, on ? 0 : 6, 1, "#FFFFFF", 1, 360, NORTH, 0, 0, null, carrier, 1, 0, 0, 1)
	od_set_light(carrier, on ? 4 : 0, 1, "#FFFFFF")

// A lamp in the dark room (17,7), on (1) or off (0): the viewer does not see it (bloom must not glow through walls)
var/obj/lamp/hidden

/mob/verb/hidlamp(on as num)
	if(!hidden)
		hidden = new(locate(17, 7, 1))
	od_set_light(hidden, on ? 2 : 0, on ? 1.5 : 0, "#FFFFFF")

// A lamp at 12,11 (1) or none (0): its light reaches the moving light's shadow behind the pillar from the east
var/obj/lamp/filler

/mob/verb/filllamp(on as num)
	if(!filler)
		filler = new(locate(12, 11, 1))
	od_set_light(filler, on ? 5 : 0, on ? 0.8 : 0, "#FFFFFF")

// A lamp at 13,8 (1) or none (0): beside the dark room's west wall (x 14), on the lit side
var/obj/lamp/wall_lamp

/mob/verb/walllamp(on as num)
	if(!wall_lamp)
		wall_lamp = new(locate(13, 8, 1))
	od_set_light(wall_lamp, on ? 5 : 0, on ? 1 : 0, "#FFFFFF")

// Many lamps (1) or none (0): 16 lamps over the floor west of the pillar and north of it, for frame cost with many lights
var/list/grid_lamps = list()

/mob/verb/lampgrid(on as num)
	for(var/obj/lamp/L in grid_lamps)
		od_set_light(L, 0, 0)
		del(L)
	grid_lamps.Cut()
	if(!on)
		return
	for(var/x in list(5, 7, 10, 12))
		for(var/y in list(11, 13, 17, 19))
			var/obj/lamp/L = new(locate(x, y, 1))
			grid_lamps += L
			od_set_light(L, 4, 0.5, "#FFE0C0")

/mob/verb/anim(kind as text)
#ifndef NOANIM
	od_light_anim(pulse, kind == "none" ? null : kind, 1, 0.8)
#endif
