// TGMC's hybrid light shadows (lighting_mask, shadow_calculator.dm), reduced: a KEEP_TOGETHER BLEND_ADD light on
// the lighting plane (10) has black overlays with render_target "SHADOW_RENDER_TARGET" (no "*"), which only feed
// the light's alpha mask filter. Plane 10 is relayed with BLEND_ADD to plane 20, which is multiplied over the map
// (TGMC: LIGHTING_PLANE -> TURF_LIGHTING_PLATE -> RENDER_PLANE_LIGHTING). A grey screen backdrop on plane 10 stands
// for the static turf lighting.
// 2,4: map light, 4,2: screen light; #404040 added, the black overlay is the middle 16x16 px.
// BYOND 516: the relayed plane shows the screen light's ring with the grey backdrop in the middle (the mask cuts the
// light, nothing black); the two black squares are drawn at the lights' own tiles, not shifted with the relayed
// plane: on plane 0 (-D HIDE0 hides them). OD drew them on plane 10: black in the ring, none at the tiles.

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "white"
	plane = -1

/atom/movable/screen
	mouse_opacity = 0

/atom/movable/screen/pm10
	screen_loc = "1,1"
	plane = 10
	appearance_flags = PLANE_MASTER
	render_target = "*light10"

/atom/movable/screen/relay10
	screen_loc = "CENTER"
	plane = 20
	render_source = "*light10"
	blend_mode = BLEND_ADD

/atom/movable/screen/pm20
	screen_loc = "1,1"
	plane = 20
	appearance_flags = PLANE_MASTER
	blend_mode = BLEND_MULTIPLY

/atom/movable/screen/backdrop
	icon = 'tiles.dmi'
	icon_state = "white"
	screen_loc = "1,1 to 7,7"
	plane = 10
	layer = 1
	color = "#808080"

/obj/light
	icon = 'tiles.dmi'
	icon_state = "white"
	plane = 10
	color = "#404040"
	blend_mode = BLEND_ADD
	appearance_flags = KEEP_TOGETHER

/atom/movable/screen/light
	icon = 'tiles.dmi'
	icon_state = "white"
	plane = 10
	color = "#404040"
	blend_mode = BLEND_ADD
	appearance_flags = KEEP_TOGETHER

/mob/eye
	invisibility = 101

/mob/eye/proc/shadow(target)
	var/mutable_appearance/s = new()
	s.icon = 'tiles.dmi'
	s.icon_state = "white"
	s.color = "#000"
	s.transform = matrix(0.5, 0, 0, 0, 0.5, 0)
	s.render_target = target
	s.blend_mode = BLEND_OVERLAY
	return s

/mob/eye/Login()
	..()
	loc = locate(4, 4, 1)
	client.screen += list(new /atom/movable/screen/pm10, new /atom/movable/screen/relay10, new /atom/movable/screen/pm20, new /atom/movable/screen/backdrop)
	var/obj/light/a = new(locate(2, 4, 1))
	a.overlays += shadow("SHADOW_RENDER_TARGET")
	a.filters += filter(type = "alpha", render_source = "SHADOW_RENDER_TARGET", flags = MASK_INVERSE)
	var/atom/movable/screen/light/b = new
	b.screen_loc = "4,2"
	b.overlays += shadow("SHADOW_RENDER_TARGET")
	b.filters += filter(type = "alpha", render_source = "SHADOW_RENDER_TARGET", flags = MASK_INVERSE)
	client.screen += b
#ifdef HIDE0
	var/atom/movable/screen/p0 = new
	p0.screen_loc = "1,1"
	p0.plane = 0
	p0.appearance_flags = PLANE_MASTER
	p0.render_target = "*p0"
	client.screen += p0
#endif
