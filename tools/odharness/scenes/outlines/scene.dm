// Outline filters measured against BYOND (T36 jump, T51 double outlines, T52 outlines too big). Each case is a
// 12x12 square (sq.dmi) in the middle of its tile on a white floor; map zoom 1, so one map pixel is one screen pixel.
// Cases sit on every second tile, row by row from the top left (see /mob/eye/Login).

/world
	view = 5
	maxx = 11
	maxy = 11
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'sq.dmi'
	icon_state = "white"

/obj/c
	icon = 'sq.dmi'
	icon_state = "sq"

/atom/movable/screen/pm5
	screen_loc = "1,1"
	plane = 5
	appearance_flags = PLANE_MASTER

/mob/eye
	invisibility = 101

/mob/eye/proc/put(n)
	// slot n (0..24) -> tile (2 + 2 * (n % 5), 10 - 2 * (n / 5))
	var/obj/c/o = new(locate(2 + 2 * (n % 5), 10 - 2 * round(n / 5), 1))
	return o

/mob/eye/Login()
	..()
	loc = locate(6, 6, 1)
#ifdef SIZES
	sizes()
	return
#endif
	var/obj/c/o
	o = put(0)
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	o = put(1)
	o.filters += filter(type = "outline", size = 2, color = "#ff0000")
	o = put(2)
	o.filters += filter(type = "outline", size = 3, color = "#ff0000")
	o = put(3)
	o.filters += filter(type = "outline", size = 2, color = "#ff000080")
	o = put(4)
	o.filters += filter(type = "outline", size = 2, color = "#ff0000", flags = OUTLINE_SHARP)
	o = put(5)
	o.filters += filter(type = "outline", size = 2, color = "#ff0000", flags = OUTLINE_SQUARE)
	// stacks
	o = put(6)
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	o = put(7)
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	o.filters += filter(type = "outline", size = 1, color = "#00ff00")
	o = put(8)
	o.filters += filter(type = "outline", size = 1, color = "#00ff00")
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	o = put(9)
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	o.filters += filter(type = "outline", size = 1, color = "#00ff00")
	o.filters += filter(type = "outline", size = 1, color = "#0000ff")
	o = put(10)
	o.filters += filter(type = "outline", size = 2, color = "#ff0000")
	o.filters += filter(type = "outline", size = 1, color = "#00ff00")
	// with a drop shadow
	o = put(11)
	o.filters += filter(type = "drop_shadow", x = 0, y = 0, size = 2, color = "#00000080")
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	o = put(12)
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	o.filters += filter(type = "drop_shadow", x = 0, y = 0, size = 2, color = "#00000080")
	// half alpha sprite
	o = put(13)
	o.icon_state = "soft"
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	// KEEP_TOGETHER with an overlay 4 px right
	o = put(14)
	o.appearance_flags = KEEP_TOGETHER
	var/mutable_appearance/ov = new()
	ov.icon = 'sq.dmi'
	ov.icon_state = "sq"
	ov.pixel_x = 4
	ov.pixel_y = 4
	o.overlays += ov
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	// overlay with its own outline (an image filter on an overlay), parent outline too
	o = put(15)
	var/image/ov2 = image('sq.dmi', icon_state = "sq")
	ov2.pixel_x = 4
	ov2.pixel_y = 4
	ov2.filters += filter(type = "outline", size = 1, color = "#0000ff")
	o.overlays += ov2
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	// scaled 2x
	o = put(16)
	o.transform = matrix(2, 0, 0, 0, 2, 0)
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	// pixel_z 6
	o = put(17)
	o.pixel_z = 6
	o.filters += filter(type = "outline", size = 1, color = "#ff0000")
	// TGMC jump: drop shadow #03020781 at y -8, size 4
	o = put(18)
	o.filters += filter(type = "drop_shadow", x = 1, y = -8, size = 4, color = "#03020781")
	// plane master with an outline; the atom has its own outline too
	o = put(19)
	o.plane = 5
	o.filters += filter(type = "outline", size = 1, color = "#00ff00")
	var/atom/movable/screen/pm5/pm = new
	pm.filters += filter(type = "outline", size = 1, color = "#ff0000")
	client.screen += pm
	// size 1 outline with alpha 128 sprite and half alpha colour stacked twice (hivelord style)
	o = put(20)
	o.filters += filter(type = "outline", size = 1, color = "#ff000080")
	o.filters += filter(type = "outline", size = 1, color = "#ff000080")
	// fractional size
	o = put(21)
	o.filters += filter(type = "outline", size = 1.5, color = "#ff0000")
	o = put(22)
	o.filters += filter(type = "outline", size = 0.5, color = "#ff0000")

// -D SIZES: sizes, alpha and flags, for the outline's shape
/mob/eye/proc/sizes()
	var/list/specs = list(
		list(1, "#ff0000", 0), list(2, "#ff0000", 0), list(3, "#ff0000", 0), list(4, "#ff0000", 0), list(5, "#ff0000", 0),
		list(2, "#ff000080", 0), list(3, "#ff000080", 0), list(4, "#ff000080", 0), list(1, "#ff000080", 0), list(6, "#ff0000", 0),
		list(3, "#ff0000", OUTLINE_SHARP), list(3, "#ff0000", OUTLINE_SQUARE), list(4, "#ff0000", OUTLINE_SHARP), list(4, "#ff0000", OUTLINE_SQUARE), list(3, "#ff0000", OUTLINE_SHARP | OUTLINE_SQUARE),
		list(2, "#ff0000", OUTLINE_SHARP), list(2, "#ff0000", OUTLINE_SQUARE), list(1, "#ff0000", OUTLINE_SHARP), list(2.5, "#ff0000", 0), list(3.5, "#ff0000", 0))
	for(var/n in 1 to length(specs))
		var/list/s = specs[n]
		var/obj/c/o = put(n - 1)
		o.filters += filter(type = "outline", size = s[1], color = s[2], flags = s[3])
	var/obj/c/soft = put(20)
	soft.icon_state = "soft"
	soft.filters += filter(type = "outline", size = 2, color = "#ff0000")
	var/obj/c/soft3 = put(21)
	soft3.icon_state = "soft"
	soft3.filters += filter(type = "outline", size = 3, color = "#ff0000")
