// PERF-11 (engine lighting, option B) proof scene. /tg/'s lighting setup in small: the turf lighting plane (10) with
// the lit backdrop (black, BACKGROUND_LAYER), its plates, the lighting plate (22, multiply over the game) with the
// emissive mask and the light_cutdown / light_cutup filters, an area with base lighting (BLEND_ADD overlay on the
// lighting plane, layer 15), walls, an emissive. The light on plane 10 comes from:
//  - default: tg's lighting objects, one a turf, corners worked out in DM as tg does (view() of the source turf,
//    falloff, over 1 scaled down, round to 1/64; light.dmi "" is tg's corner weight map);
//  - -D ENGINE: the engine (od_light_plane, od_set_light), no lighting objects.
// Sources: white 4/1, orange 5/1.5 (over 1), blue on a turf 3/1, negative white 3/-1 by the orange, green 2/0.8.
// -D SMALL: no sources and no walls at start, a white floor (the frame is the light); verb "small" puts one lamp at 8,8.
// Verbs: "nv" (cutoff 10, colours 10,25,10), "plain" (cutoff 0), "lampoff" / "lampon" (the white lamp).

// ENGINE: engine sources only; BOTH: tg's lighting objects and the engine's sources, as /tg/ on OD (each player picks
// one with the menu OpenDream > Engine lighting); default: lighting objects only
#if defined(ENGINE) || defined(BOTH)
#define ENGINE_SOURCES
#endif
#ifndef ENGINE
#define DM_OBJECTS
#endif

#define FLOOR_PLANE -6
#define LIGHTING_PLANE 10
#define RENDER_PLANE_TURF_LIGHTING 12
#define EMISSIVE_PLANE 13
#define RENDER_PLANE_EMISSIVE 14
#define RENDER_PLANE_UNLIT_GAME 20
#define RENDER_PLANE_LIGHTING 22
#define RENDER_PLANE_LIGHT_MASK 23
#define RENDER_PLANE_GAME 50
#define RENDER_PLANE_MASTER 57
#define LIGHTING_PRIMARY_LAYER 15
#define APPEARANCE_UI (RESET_COLOR|RESET_TRANSFORM|NO_CLIENT_COLOR|PIXEL_SCALE)
#define EM_MASK_MATRIX list(0,0,0,1/3, 0,0,0,1/3, 0,0,0,1/3, 0,0,0,0, 1,1,1,0)
#define LAZYINITLIST(L) if (!L) { L = list(); }
#define CLAMP01(x) max(0, min(1, x))

/world
	view = "15x15"
	maxx = 15
	maxy = 15
#ifdef ZLEVEL
	maxz = 2
#else
	maxz = 1
#endif
	turf = /turf/floor
	area = /area/dark
	mob = /mob/viewer
	icon_size = 32

/area/dark

/proc/mutable_appearance(icon, icon_state)
	var/mutable_appearance/MA = new
	MA.icon = icon
	MA.icon_state = icon_state
	return MA

// tg's base lighting: an ADD overlay on the area, on the lighting plane (lighting_area.dm add_base_lighting)
/area/full/New()
	..()
	var/mutable_appearance/light = mutable_appearance('light.dmi', "white")
	light.plane = LIGHTING_PLANE
	light.layer = LIGHTING_PRIMARY_LAYER
	light.blend_mode = BLEND_ADD
	light.appearance_flags = RESET_TRANSFORM | RESET_ALPHA | RESET_COLOR
	light.alpha = 128
	light.color = "#FFE0C0"
	overlays += light

/turf/floor
	icon = 'light.dmi'
	icon_state = "floor"
	plane = FLOOR_PLANE

#ifdef SMALL
/turf/floor
	icon_state = "white"
#endif

/turf/wall
	icon = 'light.dmi'
#ifdef SMALL
	icon_state = "white"
#else
	icon_state = "wall"
#endif
	plane = FLOOR_PLANE
	opacity = 1

/obj/lamp
	icon = 'light.dmi'
	icon_state = "lamp"
	plane = FLOOR_PLANE
	layer = 3
	var/range = 0
	var/power = 0
	var/lcolor = "#FFFFFF"

/obj/glow
	icon = 'light.dmi'
	icon_state = "glow"
	plane = FLOOR_PLANE
	layer = 3

/obj/glow/New()
	..()
	var/mutable_appearance/em = mutable_appearance('light.dmi', "glow")
	em.plane = EMISSIVE_PLANE
	em.appearance_flags = KEEP_APART | RESET_COLOR
	overlays += em

/atom/movable/lighting_object
	icon = 'lightobj.dmi'
	icon_state = "lighting_dark"
	plane = LIGHTING_PLANE
	appearance_flags = RESET_COLOR | RESET_ALPHA | RESET_TRANSFORM
	mouse_opacity = 0
	invisibility = 20
	layer = 0.01

/atom/movable/screen
	var/list/filter_cache
	var/list/filter_data

// tg's add_filter / remove_filter (datum.dm), the parts that set filters
/atom/movable/screen/proc/add_filter(name, priority, list/params)
	LAZYINITLIST(filter_data)
	LAZYINITLIST(filter_cache)
	var/list/p = params.Copy()
	p["name"] = name
	p["priority"] = priority
	var/at = length(filter_data) + 1
	for(var/i in 1 to length(filter_data))
		var/list/info = filter_data[i]
		if(info["priority"] > priority)
			at = i
			break
	filter_data.Insert(at, list(p))
	var/list/arguments = p.Copy()
	arguments -= "priority"
	filter_cache.Insert(at, filter(arglist(arguments)))
	filters = filter_cache

/atom/movable/screen/proc/remove_filter(list/names)
	var/list/new_data = list()
	var/list/new_cache = list()
	for(var/i in 1 to length(filter_data))
		var/list/info = filter_data[i]
		if(!(info["name"] in names))
			new_data += list(info)
			new_cache += filter_cache[i]
	filter_data = new_data
	filter_cache = new_cache
	filters = filter_cache

/atom/movable/screen/plane_master
	screen_loc = "CENTER"
	appearance_flags = PLANE_MASTER
	var/list/relays_to // plane, layer, blend, colour

/atom/movable/screen/plane_master/proc/relays(client/C)
	for(var/list/r in relays_to)
		var/atom/movable/screen/relay/R = new
		R.render_source = render_target
		R.plane = r[1]
		R.layer = r[2]
		R.blend_mode = r[3]
		if(length(r) > 3)
			R.color = r[4]
		C.screen += R

/atom/movable/screen/relay
	screen_loc = "1,1"
	appearance_flags = PASS_MOUSE | NO_CLIENT_COLOR | KEEP_TOGETHER

/atom/movable/screen/plane_master/floor
	plane = FLOOR_PLANE
	render_target = "*Floor #0"
	relays_to = list(list(RENDER_PLANE_UNLIT_GAME, 1494, BLEND_OVERLAY), list(RENDER_PLANE_LIGHT_MASK, 1494, BLEND_OVERLAY), list(RENDER_PLANE_EMISSIVE, 1494, BLEND_OVERLAY, "#000000"))

/atom/movable/screen/plane_master/emissive
	plane = EMISSIVE_PLANE
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR
	render_target = "*Emissive #0"
	relays_to = list(list(RENDER_PLANE_EMISSIVE, 1513, BLEND_OVERLAY))

/atom/movable/screen/plane_master/unlit
	plane = RENDER_PLANE_UNLIT_GAME
	render_target = "*Unlit #0"
	relays_to = list(list(RENDER_PLANE_GAME, 1520, BLEND_OVERLAY))

/atom/movable/screen/plane_master/turf_lighting
	plane = LIGHTING_PLANE
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR
	render_target = "*Turf Lighting #0"
	relays_to = list(list(RENDER_PLANE_TURF_LIGHTING, 1510, BLEND_ADD))

/atom/movable/screen/plane_master/turf_lighting_plate
	plane = RENDER_PLANE_TURF_LIGHTING
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR
	render_target = "*Turf lighting plate #0"
	relays_to = list(list(RENDER_PLANE_LIGHTING, 1512, BLEND_ADD))

/atom/movable/screen/plane_master/emissive_slate
	plane = RENDER_PLANE_EMISSIVE
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR
	render_target = "*RENDER_PLANE_EMISSIVE #0"

/atom/movable/screen/plane_master/emissive_slate/New()
	..()
	add_filter("em_block_masking", 2, list("type" = "color", "color" = EM_MASK_MATRIX))

/atom/movable/screen/plane_master/lighting
	plane = RENDER_PLANE_LIGHTING
	render_target = "*Lighting plate #0"
	relays_to = list(list(RENDER_PLANE_GAME, 1522, BLEND_MULTIPLY))

/atom/movable/screen/plane_master/lighting/New()
	..()
	add_filter("emissives", 1, list("type" = "alpha", "render_source" = "*RENDER_PLANE_EMISSIVE #0", "flags" = MASK_INVERSE))
	set_light_cutoff(0)

// tg's set_light_cutoff (render_plate.dm)
/atom/movable/screen/plane_master/lighting/proc/set_light_cutoff(cutoff, list/colours)
	remove_filter(list("light_cutdown", "light_cutup"))
	var/ratio = cutoff / 100
	if(!colours)
		colours = list(0, 0, 0)
	var/red = colours[1] / 100
	var/green = colours[2] / 100
	var/blue = colours[3] / 100
	add_filter("light_cutdown", 3, list("type" = "color", "color" = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, -(ratio + red),-(ratio + green),-(ratio + blue),0)))
	add_filter("light_cutup", 4, list("type" = "color", "color" = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, ratio + red,ratio + green,ratio + blue,0)))

/atom/movable/screen/plane_master/light_mask
	plane = RENDER_PLANE_LIGHT_MASK
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR | KEEP_TOGETHER
	color = list(255,255,255,255, 255,255,255,255, 255,255,255,255, 255,255,255,255, 0,0,0,0)
	blend_mode = BLEND_MULTIPLY
	render_target = "*RENDER_PLANE_LIGHT_MASK #0"
	relays_to = list(list(RENDER_PLANE_GAME, 1523, BLEND_MULTIPLY, list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, 0,0,0,1)))

/atom/movable/screen/plane_master/game
	plane = RENDER_PLANE_GAME
	render_target = "*Game plate #0"
	relays_to = list(list(RENDER_PLANE_MASTER, 1550, BLEND_OVERLAY))

/atom/movable/screen/plane_master/master
	plane = RENDER_PLANE_MASTER

/atom/movable/screen/backdrop
	icon = 'light.dmi'
	icon_state = "white"
	screen_loc = "WEST,SOUTH to EAST,NORTH"
	plane = LIGHTING_PLANE

/atom/movable/screen/backdrop/lit
	appearance_flags = APPEARANCE_UI | KEEP_TOGETHER
	invisibility = 20
	layer = BACKGROUND_LAYER + 21
	color = "#000"

/atom/movable/screen/backdrop/unlit
	appearance_flags = APPEARANCE_UI
	layer = BACKGROUND_LAYER + 20

var/list/lamps = list()
var/turf/blue_turf

/world/New()
	..()
#ifdef SMALL
	od_light_plane(LIGHTING_PLANE, 0.01, 20)
	for(var/turf/T in world)
		od_light_tile(T)
	return
#endif
	// A short wall south-east of the white lamp, a short wall by the orange lamp (the viewer at 8,8 sees both sides)
	for(var/y in 2 to 4)
		new /turf/wall(locate(6, y, 1))
	new /turf/wall(locate(10, 8, 1))
	new /turf/wall(locate(11, 8, 1))
	// Base lighting area in the south-east corner
	var/area/full/A = new
	for(var/turf/T in block(locate(13, 1, 1), locate(15, 4, 1)))
		A.contents += T
	lamps += new_lamp(4, 6, 4, 1, "#FFFFFF")
	lamps += new_lamp(11, 11, 5, 1.5, "#FF8000")
	lamps += new_lamp(12, 10, 3, -1, "#FFFFFF")
	lamps += new_lamp(4, 12, 2, 0.8, "#80FF80")
	new /obj/glow(locate(2, 14, 1))
	blue_turf = locate(10, 4, 1)
#ifdef ZLEVEL
	// Level 2 over level 1: a lamp there by three open turfs; its light goes down onto level 1 under them (tg's
	// multiz light)
	for(var/turf/T in block(locate(1, 1, 2), locate(15, 15, 2)))
		new /turf/floor(T)
	upper_lamp = new(locate(9, 6, 2))
	upper_lamp.range = 4
	upper_lamp.power = 1.2
	upper_lamp.lcolor = "#FFFFFF"
	holes = list(locate(9, 7, 2), locate(10, 6, 2), locate(8, 5, 2))
#endif
	// As tg: no lighting objects in an area without static lighting (the base lit corner): the blue light does not
	// reach into it, the backdrop and the base lighting show there
#ifdef ENGINE_SOURCES
	// The plane by level, as tg's offset planes per z: the plain call names a plane with no master, z 1 the real one
	od_light_plane(LIGHTING_PLANE + 900, 0.01, 20)
	od_light_plane(LIGHTING_PLANE, 0.01, 20, 1)
#ifndef NOMASK
	for(var/turf/T in world)
		if(!istype(T.loc, /area/full))
			od_light_tile(T)
#endif
	for(var/obj/lamp/L in lamps)
		od_set_light(L, L.range, L.power, L.lcolor)
	od_set_light(blue_turf, 3, 1, "#4060FF")
#ifdef ZLEVEL
	od_light_zlink(2, 1)
	for(var/turf/T in holes)
		od_light_zopen(T)
	od_set_light(upper_lamp, upper_lamp.range, upper_lamp.power, upper_lamp.lcolor)
#endif
#endif
#ifdef DM_OBJECTS
	for(var/turf/T in world)
		if(!istype(T.loc, /area/full))
			new /atom/movable/lighting_object(T)
	relight()
#endif
#ifdef BOTH
	// A player with engine lighting on does not see the lighting objects
	od_light_hide('lightobj.dmi')
#endif

/proc/new_lamp(x, y, range, power, lcolor)
	var/obj/lamp/L = new(locate(x, y, 1))
	L.range = range
	L.power = power
	L.lcolor = lcolor
	return L

// tg's corner lighting in DM (lighting_source.dm, lighting_corner.dm, lighting_object.dm), all sources at once.
// A corner is the south-west corner of tile (cx, cy): key "cx,cy", at (cx - 0.5, cy - 0.5).
var/list/corner_lum

/proc/add_source(turf/S, range, power, lcolor)
	if(!range || !power)
		return
	if(range < 1.4)
		range = 1.4
	var/list/rgb = rgb2num(lcolor)
	var/list/seen = list()
	for(var/turf/T in view(ceil(range), S))
		if(T.opacity)
			continue
		for(var/c in 0 to 3)
			var/cx = T.x + (c & 1)
			var/cy = T.y + (c >> 1)
			var/key = "[cx],[cy]"
			if(seen[key])
				continue
			seen[key] = 1
			var/dx = cx - 0.5 - S.x
			var/dy = cy - 0.5 - S.y
			var/f = (1 - CLAMP01(sqrt(dx * dx + dy * dy + 1) / max(1, range))) * power
			var/list/lum = corner_lum[key]
			if(!lum)
				lum = list(0, 0, 0)
				corner_lum[key] = lum
			lum[1] += f * rgb[1] / 255
			lum[2] += f * rgb[2] / 255
			lum[3] += f * rgb[3] / 255

var/obj/lamp/upper_lamp
var/list/holes = list()

// tg's impacted_corners, multi-z part: a seen clear turf of level 2 that is open passes the light to the clear turf
// under it; the corner's falloff counts the level between (dz -1)
/proc/add_source_down(turf/S, range, power, lcolor)
	var/list/rgb = rgb2num(lcolor)
	var/list/seen = list()
	for(var/turf/T in view(ceil(range), S))
		if(T.opacity || T.z != S.z || !(T in holes))
			continue
		var/turf/B = locate(T.x, T.y, T.z - 1)
		if(!B || B.opacity)
			continue
		for(var/c in 0 to 3)
			var/cx = B.x + (c & 1)
			var/cy = B.y + (c >> 1)
			var/key = "[cx],[cy]"
			if(seen[key])
				continue
			seen[key] = 1
			var/dx = cx - 0.5 - S.x
			var/dy = cy - 0.5 - S.y
			var/f = (1 - CLAMP01(sqrt(dx * dx + dy * dy + 1 + 1) / max(1, range))) * power
			var/list/lum = corner_lum[key]
			if(!lum)
				lum = list(0, 0, 0)
				corner_lum[key] = lum
			lum[1] += f * rgb[1] / 255
			lum[2] += f * rgb[2] / 255
			lum[3] += f * rgb[3] / 255

/proc/relight()
	corner_lum = list()
	for(var/obj/lamp/L in lamps)
		if(L.loc)
			add_source(L.loc, L.range, L.power, L.lcolor)
	add_source(blue_turf, 3, 1, "#4060FF")
	if(upper_lamp)
		add_source_down(upper_lamp.loc, upper_lamp.range, upper_lamp.power, upper_lamp.lcolor)
	for(var/atom/movable/lighting_object/O in world)
		var/turf/T = O.loc
		var/list/sw = corner(T.x, T.y)
		var/list/se = corner(T.x + 1, T.y)
		var/list/nw = corner(T.x, T.y + 1)
		var/list/ne = corner(T.x + 1, T.y + 1)
		if(max(sw[4], se[4], nw[4], ne[4]) <= 1e-6)
			O.icon_state = "lighting_dark"
			O.color = null
			continue
		O.icon_state = ""
		O.color = list(sw[1], sw[2], sw[3], 0, se[1], se[2], se[3], 0, nw[1], nw[2], nw[3], 0, ne[1], ne[2], ne[3], 0, 0, 0, 0, 1)

// update_objects: over 1 scales down, round to 1/64; the 4th value is the largest channel before that
/proc/corner(cx, cy)
	var/list/lum = corner_lum["[cx],[cy]"]
	if(!lum)
		return list(0, 0, 0, 0)
	var/largest = max(lum[1], lum[2], lum[3])
	var/s = largest > 1 ? 1 / largest : 1
	return list(round(lum[1] * s, 1 / 64), round(lum[2] * s, 1 / 64), round(lum[3] * s, 1 / 64), largest)

/mob/viewer
	invisibility = 101
	see_invisible = 25

/mob/viewer/Login()
	..()
	loc = locate(8, 8, 1)
	var/list/pms = list(new /atom/movable/screen/plane_master/floor, new /atom/movable/screen/plane_master/unlit,
		new /atom/movable/screen/plane_master/turf_lighting, new /atom/movable/screen/plane_master/turf_lighting_plate,
		new /atom/movable/screen/plane_master/emissive, new /atom/movable/screen/plane_master/emissive_slate,
		new /atom/movable/screen/plane_master/light_mask, new /atom/movable/screen/plane_master/game,
		new /atom/movable/screen/plane_master/master)
	var/atom/movable/screen/plane_master/lighting/lighting = new
	pms += lighting
	for(var/atom/movable/screen/plane_master/P in pms)
		client.screen += P
		P.relays(client)
	client.screen += new /atom/movable/screen/backdrop/lit
	client.screen += new /atom/movable/screen/backdrop/unlit
#ifdef NV
	lighting.set_light_cutoff(10, list(10, 25, 10))
#endif

/mob/viewer/proc/plate()
	return locate(/atom/movable/screen/plane_master/lighting) in client.screen

/mob/viewer/verb/nv()
	var/atom/movable/screen/plane_master/lighting/L = plate()
	L.set_light_cutoff(10, list(10, 25, 10))

/mob/viewer/verb/plain()
	var/atom/movable/screen/plane_master/lighting/L = plate()
	L.set_light_cutoff(0)

/mob/viewer/verb/lampoff()
	var/obj/lamp/L = lamps[1]
	L.loc = null
#ifdef ENGINE_SOURCES
	od_set_light(L, 0, 0)
#endif
#ifdef DM_OBJECTS
	relight()
#endif

/mob/viewer/verb/lampon()
	var/obj/lamp/L = lamps[1]
	L.loc = locate(4, 6, 1)
#ifdef ENGINE_SOURCES
	od_set_light(L, L.range, L.power, L.lcolor)
#endif
#ifdef DM_OBJECTS
	relight()
#endif

// The round's choice for every player (as /tg/'s OD_ENGINE_LIGHTING_ONLY): 1 the engine's light for all, 0 each picks
/mob/viewer/verb/force(on as num)
	od_light_force(on)

#ifdef SMALL
/mob/viewer/verb/small(range as num, power as num, offy as num)
	var/obj/lamp/L = length(lamps) ? lamps[1] : null
	if(!L)
		L = new(locate(8, 8, 1))
		L.icon = null
		lamps += L
	od_set_light(L, range, power, "#FFFFFF", 1, 360, NORTH, 0, offy)

// Two rooms with a doorway between them (7,8), rooms' inner corners, a window (10,3) in a wall row, all seen
/mob/viewer/verb/room()
	sight |= SEE_TURFS
	for(var/turf/T in world)
		var/inside = (T.x in 2 to 6) && (T.y in 5 to 11) || (T.x in 8 to 13) && (T.y in 4 to 12) || (T.x in 8 to 13) && T.y == 2
		if(!inside && !(T.x == 7 && T.y == 8) && !(T.x == 10 && T.y == 3))
			var/turf/wall/W = new /turf/wall(T)
			od_light_tile(W)

// Walls at "x,y x,y ..." and nowhere else
/mob/viewer/verb/walls(tiles as text)
	sight |= SEE_TURFS
	for(var/turf/wall/W in world)
		var/turf/F = new /turf/floor(W)
		od_light_tile(F)
	for(var/tile in splittext(tiles, " "))
		var/list/at = splittext(tile, ",")
		if(length(at) == 2)
			var/turf/W = new /turf/wall(locate(text2num(at[1]), text2num(at[2]), 1))
			od_light_tile(W)

// A white square on tile x, y that reaches 8 px over the tile east of it
/mob/viewer/verb/overhang(x as num, y as num)
	var/obj/O = new(locate(x, y, 1))
	O.icon = 'light.dmi'
	O.icon_state = "white"
	O.plane = FLOOR_PLANE
	O.pixel_x = 8

/mob/viewer/verb/sees(turfs as num)
	sight = turfs ? SEE_TURFS : 0

/mob/viewer/verb/lamp(x as num, y as num, range as num, power as num, offx as num, offy as num)
	var/obj/lamp/L = new(locate(x, y, 1))
	L.icon = null
	lamps += L
	od_set_light(L, range, power, "#FFFFFF", 1, 360, NORTH, offx, offy)

// The first lamp's light changes every frame, so each frame is drawn
/mob/viewer/verb/pulse()
	od_light_anim(lamps[1], "pulse")

/mob/viewer/verb/nolamps()
	for(var/obj/lamp/L in lamps)
		od_set_light(L, 0, 0)
		del(L)
	lamps.Cut()
#endif

/client
	fps = 60
