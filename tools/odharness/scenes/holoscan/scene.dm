// T57 (TGMC: construction holograms are cut off at the bottom, in some places at the top). makeHologram
// (code/__HELPERS/visual_effects.dm) gives an atom a scanline overlay: an atom with render_target "*HoloScanline n",
// RESET_TRANSFORM, scaled to the atom's icon size when that is bigger than 32 px, and an alpha mask filter with
// that render source. Here the scanline is all white (keeps everything): each orange icon must show whole.
// 3,5: 32x32 icon. 5,5: 32x48 icon (TGMC barricades are 32x42). 7,5: 32x48, KEEP_TOGETHER with an overlay.

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	fps = 20
	map_format = SIDE_MAP

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/obj/holo
	icon = 'tiles.dmi'
	icon_state = "short"
	layer = 4.7

/obj/holo/tall
	icon = 'tall.dmi'
	icon_state = "tall"

var/uid_scan = 0

/atom/proc/makeHologram(height)
	var/atom/movable/scanline = new(null)
	scanline.icon = 'tiles.dmi'
	scanline.icon_state = "scan"
	scanline.appearance_flags |= RESET_TRANSFORM
	if(height > 32)
		scanline.transform = matrix().Scale(1, height / 32)
	scanline.render_target = "*HoloScanline [uid_scan]"
	uid_scan++
	filters += filter(type = "alpha", render_source = scanline.render_target)
	overlays += scanline
	del(scanline)

/world/New()
	..()
	var/obj/holo/a = new(locate(3, 5, 1))
	a.makeHologram(32)
	var/obj/holo/tall/b = new(locate(5, 5, 1))
	b.makeHologram(48)
	var/obj/holo/tall/c = new(locate(7, 5, 1))
	c.appearance_flags = KEEP_TOGETHER
	c.overlays += image('tiles.dmi', icon_state = "short", pixel_y = 4)
	c.makeHologram(48)

/mob/Login()
	..()
	loc = locate(5, 4, 1)
