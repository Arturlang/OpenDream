// Render targets whose source changes over time (/tg/ playtest 3).
// 3,5 holo: /tg/ makeHologram: a white icon, an overlay atom with RESET_TRANSFORM and render_target "*HoloScanline 0"
//   (r.dmi "scan": 4 frames of 2 ticks, frame k a white band in rows 8k..8k+7 from the top), an alpha mask filter
//   with that render source. The visible band must move down a quarter each 2 ticks. 3,7: the same, KEEP_TOGETHER,
//   with a render_target. 7,7: /tg/ holoray: the scan line state itself with a render_target and a glow overlay.
// 3,3 eyelid inside an organ obj; 7,3 made after 1 s, its eyelids set again each 1.3 s; 5,7 made far away (90,90),
// moved here after 1 s.
// 5,5 eyes (KEEP_TOGETHER, as /tg/ humans) and 7,5 the same without KEEP_TOGETHER: /tg/ eyelids: a blue body; an
//   eyelid obj (red) in vis_contents with render_target "*lid N", blinking by a looping animate() of its alpha
//   (0 for 5 ticks, 255 for 5 ticks); an overlay with that render source. Red must come and go.

/world
	view = 3
	maxx = 100
	maxy = 100
	maxz = 1
	fps = 20
	turf = /turf/floor

/client
	fps = 60

/turf/floor
	icon = 'r.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/obj/holo
	icon = 'r.dmi'
	icon_state = "white"

/obj/holo/New()
	..()
	var/atom/movable/scanline = new(null)
	scanline.icon = 'r.dmi'
	scanline.icon_state = "scan"
	scanline.appearance_flags |= RESET_TRANSFORM
	var/static/uid_scan = 0
	scanline.render_target = "*HoloScanline [uid_scan]"
	uid_scan++
	filters += filter(type = "alpha", render_source = scanline.render_target)
	overlays += scanline
	del(scanline)

// A /tg/ holopad hologram copies a human's look: KEEP_TOGETHER, filters on the group; makeHologram gives it a
// render_target (no "*": it is drawn too)
/obj/holo/kt
	appearance_flags = KEEP_TOGETHER
	render_target = "HOLOGRAM 0"

// /tg/ holoray: an animated icon with a render_target (no "*") and a glow overlay with that render source
/obj/ray
	icon = 'r.dmi'
	icon_state = "scan"
	render_target = "holoray#0"

/obj/ray/New()
	..()
	var/atom/movable/glow = new(null)
	glow.render_source = render_target
	overlays += glow
	del(glow)

/obj/eyes
	icon = 'r.dmi'
	icon_state = "body"
	appearance_flags = KEEP_TOGETHER

/obj/eyes/flat
	appearance_flags = 0

// Faces EAST, turns WEST after 1.5 s: the eyelid follows (VIS_INHERIT_DIR), lid4 is yellow east, magenta west
/obj/eyes/turned
	dir = EAST

/obj/lid
	icon = 'r.dmi'
	icon_state = "lid"
	vis_flags = VIS_INHERIT_DIR | VIS_INHERIT_PLANE | VIS_INHERIT_ID

// /tg/: the eyelid's loc is the eyes organ, inside the mob
/obj/eyes/nested
	var/obj/organ

/obj/eyes/New(loc, n, lid_state = "lid")
	..()
	var/obj/lid/L
	if(istype(src, /obj/eyes/nested))
		var/obj/eyes/nested/N = src
		N.organ = new /obj(src)
		L = new(N.organ)
	else
		L = new(null)
	L.icon_state = lid_state
	eyelids(L, n)

/// As /tg/'s get_eyelid_overlays: run at each body update
/obj/eyes/proc/eyelids(obj/lid/L, n)
	L.render_target = "*lid [n]"
	vis_contents += L
	animate(L, alpha = 0, time = 0, loop = -1)
	animate(time = 5)
	animate(alpha = 255, time = 0)
	animate(time = 5)
	var/mutable_appearance/O = new()
	O.render_source = "*lid [n]"
	overlays.Cut()
	overlays += O

// Made 1 s after login, its body updated each 1.3 s (eyelids set again, as /tg/ update_body)
/obj/eyes/late/New(loc, n)
	..()
	spawn(13)
		while(src)
			eyelids(vis_contents[1], n)
			sleep(13)

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	new /obj/holo(locate(3, 5, 1))
	new /obj/holo/kt(locate(3, 7, 1))
	new /obj/ray(locate(7, 7, 1))
	new /obj/eyes(locate(5, 5, 1), 1)
	new /obj/eyes/flat(locate(7, 5, 1), 2)
	new /obj/eyes/nested(locate(3, 3, 1), 4)
	var/obj/eyes/turned/T = new(locate(5, 3, 1), 3, "lid4")
	spawn(15)
		T.dir = WEST
	spawn(10)
		new /obj/eyes/late(locate(7, 3, 1), 5)
	// /tg/ humans made out of the viewer's sight (round start, another room): their eyelids blink there, then come
	// into view
	var/obj/eyes/nested/far = new(locate(90, 90, 1), 6)
	spawn(10)
		far.loc = locate(5, 7, 1)
