// TG-47 / TG-51: /tg/ draws weather (datum/weather/update_areas) and base lighting of space and fullbright areas
// (area/add_base_lighting) as overlays ON AREAS. BYOND draws an area's appearance on each turf of the area.
// Columns x 1-3: /area/under, an icon of its own at AREA_LAYER (column 2 has a clear turf), and base lighting:
//   a white overlay, BLEND_ADD, on the lighting plane (10, BLEND_MULTIPLY plane master over a grey backdrop),
//   as tg's add_base_lighting. A white obj at (1,5) stands in it ("mobs in space").
// Columns x 4-6: /area/storm (invisibility 20, as tg), overlays added after the join: "storm" (animated, green,
//   alpha 128) on plane 2, "dot" on plane 3 (plane master with render_target, relayed to plane 4).
// Columns x 7-9: /area/above, icon "yellow" at layer 3.5, overlay on plane 2 set in world/New (before the join).
// (8,8,1) has the turf (5,5,2) of /area/storm in vis_contents.
// Verbs: storm_off, storm_on, move ((2,8,1) goes to /area/storm), back, star (base light colour changes).
/world
	view = 4
	fps = 20
	mob = /mob/viewer

/world/New()
	..()
	var/area/above/A = locate() in world
	var/mutable_appearance/MA = ma('weather.dmi', "storm", 1, 2)
	MA.color = "#ff0000"
	MA.alpha = 100
	A.overlays += MA
	var/turf/T = locate(8, 8, 1)
	T.vis_contents += locate(5, 5, 2)
	var/area/under/U = locate() in world
	U.overlays += base_light("#404040")

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/hole
	icon = 'tiles.dmi'
	icon_state = "hole"

/turf/open
	icon = null

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "crate"

/obj/spaceman
	name = "spaceman"
	icon = 'tiles.dmi'
	icon_state = "mob"

/area/under
	icon = 'tiles.dmi'
	icon_state = "red"

/area/storm
	invisibility = 20

/area/above
	icon = 'dot16.dmi'
	icon_state = "yellow"
	layer = 3.5

/obj/plane3
	appearance_flags = PLANE_MASTER
	plane = 3
	render_target = "*W3"
	screen_loc = "CENTER"

/obj/relay3
	plane = 4
	render_source = "*W3"
	screen_loc = "1,1"

/obj/lightmaster
	appearance_flags = PLANE_MASTER
	plane = 10
	blend_mode = BLEND_MULTIPLY
	screen_loc = "CENTER"

// The dark of the lighting plane: grey, below the map's lights on it
/obj/lightdark
	icon = 'tiles.dmi'
	icon_state = "mob"
	color = "#808080"
	plane = 10
	layer = BACKGROUND_LAYER + 1
	screen_loc = "SOUTHWEST to NORTHEAST"

/proc/ma(icon, state, layer, plane)
	var/mutable_appearance/M = new
	M.icon = icon
	M.icon_state = state
	M.layer = layer
	M.plane = plane
	return M

/proc/base_light(colour)
	var/mutable_appearance/L = ma('tiles.dmi', "mob", 1, 10)
	L.color = colour
	L.blend_mode = BLEND_ADD
	L.appearance_flags = RESET_TRANSFORM | RESET_ALPHA | RESET_COLOR
	return L

/proc/storm_overlays()
	var/mutable_appearance/S = ma('weather.dmi', "storm", 1, 2)
	S.color = "#00ff00"
	S.alpha = 128
	var/mutable_appearance/D = ma('dot16.dmi', "dot", 1, 3)
	return list(S, D)

/mob/viewer
	icon = 'tiles.dmi'
	icon_state = "mob"
	see_invisible = 25

/mob/viewer/Login()
	..()
	name = "viewer"
	loc = locate(5, 5, 1)
	client.screen += new /obj/plane3
	client.screen += new /obj/relay3
	client.screen += new /obj/lightmaster
	client.screen += new /obj/lightdark
	new /obj/spaceman(locate(1, 5, 1))
	spawn(10)
		storm_on()
#ifdef AFTER
		// BYOND reference of the state after the case's verbs (no verbs typed into DreamSeeker)
		sleep(5)
		move()
		star()
		storm_off()
#endif

/mob/viewer/verb/storm_on()
	var/area/storm/S = locate() in world
	S.overlays += storm_overlays()
	world.log << "storm on"

/mob/viewer/verb/storm_off()
	var/area/storm/S = locate() in world
	S.overlays -= storm_overlays()
	world.log << "storm off"

/mob/viewer/verb/move()
	var/area/storm/S = locate() in world
	S.contents += locate(2, 8, 1)
	world.log << "moved"

/mob/viewer/verb/back()
	var/area/under/U = locate() in world
	U.contents += locate(2, 8, 1)
	world.log << "back"

/mob/viewer/verb/star()
	var/area/under/U = locate() in world
	U.overlays -= base_light("#404040")
	U.overlays += base_light("#004000")
	world.log << "star"
