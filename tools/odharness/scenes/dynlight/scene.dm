// PERF-11 step B: a moving light (/tg/'s overlay lights) carried by a mob. The light plane (10) multiplies the game; it
// holds a black backdrop and the light. Default: the engine (od_set_light Holder + Dynamic, walls stop it). -D OLD: tg's
// way, an image underlay on the holder (light288.dmi: tg's profile, range 5; BLEND_ADD, alpha min(230, power*120+30)).
// The carrier (holds the light) starts at 13,10 facing east; a short wall at x 15, y 8 to 12. The viewer stands at
// 16,14, north-east of the wall: it sees the tiles behind the wall that the light reaches only through it.
// Verbs: go(dir) the carrier one step (a slow glide), face(dir), walls(on) (engine: walls stop the light or not),
// beam(on) (cast 3 tiles ahead, tg's directional), power(p) (below 0 takes light away), put(x, y) the carrier.

#define LIGHTING_PLANE 10

/world
	maxx = 30
	maxy = 24
	maxz = 1
	fps = 20
	view = 7
	turf = /turf/floor
	mob = /mob/viewer

/turf/floor
	icon = 'light.dmi'
	icon_state = "floor"

/turf/wall
	icon = 'light.dmi'
	icon_state = "wall"
	opacity = 1
	density = 1

/obj/flashlight
	var/range = 5
	var/power = 1
	var/walls = 1
	var/cast = 0

/mob/carrier
	icon = 'light.dmi'
	icon_state = "lamp"
	layer = 5
	glide_size = 4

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

var/obj/flashlight/torch
var/mob/carrier/carrier
var/image/old_light
var/image/old_cone

/world/New()
	..()
	for(var/y in 8 to 12)
		new /turf/wall(locate(15, y, 1))
	carrier = new(locate(13, 10, 1))
	carrier.dir = EAST
	torch = new(carrier)
#ifndef OLD
	od_light_plane(LIGHTING_PLANE, 0.01, 0, null, 1)
#ifndef NOCONE
	od_light_cone('light_cone.dmi')
#endif
#endif
	relight()

/mob/viewer/Login()
	..()
	loc = locate(16, 14, 1)
	client.screen += new /atom/movable/screen/lighting
	client.screen += new /atom/movable/screen/backdrop

/proc/relight()
	var/mob/M = torch.loc
#ifdef OLD
	if(old_light)
		M.underlays -= old_light
	old_light = image('light288.dmi', icon_state = "light")
	old_light.plane = LIGHTING_PLANE
	old_light.blend_mode = torch.power > 0 ? BLEND_ADD : BLEND_SUBTRACT
	old_light.alpha = min(230, abs(torch.power) * 120 + 30)
	old_light.appearance_flags = RESET_COLOR | RESET_ALPHA | RESET_TRANSFORM
	old_light.pixel_x = -128
	old_light.pixel_y = -128
	if(torch.cast)
		var/d = torch.cast
		var/turf/T = M.loc
		for(var/i in 1 to torch.cast)
			T = get_step(T, M.dir)
			if(!T || T.opacity)
				d = i
				break
		var/dx = M.dir & EAST ? 1 : (M.dir & WEST ? -1 : 0)
		var/dy = M.dir & NORTH ? 1 : (M.dir & SOUTH ? -1 : 0)
		if(!dx || !dy)
			old_light.pixel_x += dx * 32 * d
			old_light.pixel_y += dy * 32 * d
	M.underlays += old_light
	// tg's directional light also has a cone round the holder (light_overlay.dm: light_cone.dmi, 96 px, centred)
	if(old_cone)
		M.underlays -= old_cone
		old_cone = null
	if(torch.cast)
		old_cone = image('light_cone.dmi', icon_state = "light")
		old_cone.plane = LIGHTING_PLANE
		old_cone.appearance_flags = RESET_COLOR | RESET_ALPHA | RESET_TRANSFORM
		old_cone.alpha = min(120, abs(torch.power) * 60 + 15)
		old_cone.blend_mode = torch.power > 0 ? BLEND_ADD : BLEND_SUBTRACT
		old_cone.transform = matrix().Translate(-32, -32)
		M.underlays += old_cone
#else
	od_set_light(torch, torch.range, torch.power, "#FFFFFF", 1, 360, NORTH, 0, 0, null, M, 1, torch.cast, 0, torch.walls)
#endif

/mob/verb/go(d as num)
	step(carrier, d)
#ifdef OLD
	relight()
#endif

/mob/verb/face(d as num)
	carrier.dir = d
#ifdef OLD
	relight()
#endif

/mob/verb/put(x as num, y as num)
	carrier.loc = locate(x, y, 1)
#ifdef OLD
	relight()
#endif

/mob/verb/walls(on as num)
	torch.walls = on
	relight()

/mob/verb/beam(on as num)
	torch.cast = on ? 3 : 0
	relight()

/mob/verb/power(p as num)
	torch.power = p
	relight()

// A wall row at y 18, x 19 to 21 (the light below its middle lights the faces of all three: through the corners)
/mob/verb/row()
	for(var/x in 19 to 21)
		new /turf/wall(locate(x, 18, 1))
