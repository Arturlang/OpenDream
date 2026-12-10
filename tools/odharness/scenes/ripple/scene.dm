// TG-11: filter(type = "ripple"). 18 cells of 64x64 icons, each pixel codes its own place (grad.dmi: R = 32 + 3x,
// G = 32 + 3y), so a shot gives the move of each pixel. Cell 0 has no filter. Parameters stay still (no animate),
// except -D ANIM: tg's stasis ripple loop on every cell. Client cases "ripple" and "rippleanim".
/world
	view = "19x12"
	maxx = 19
	maxy = 12
	maxz = 1
	turf = /turf/floor
	fps = 20

/client
	fps = 60

/turf/floor
	icon = 'floor.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/obj/cell
	icon = 'grad.dmi'
	icon_state = "grad"

// tg's stasis status effect (debuffs.dm, on_apply). Its first step has no change: OD's loop stood still.
/obj/cell/proc/stasis_anim()
	var/F = filters[1]
	animate(F, radius = 0, time = 2, size = 2, easing = JUMP_EASING, loop = -1, flags = ANIMATION_PARALLEL)
	animate(radius = 32, time = 15, size = 0)

/proc/ripple_cells()
	return list(
		null,
		list("size" = 4, "repeat" = 8, "radius" = 24, "falloff" = 1),
		list("size" = 4, "repeat" = 8, "radius" = 24, "falloff" = 0),
		list("size" = 4, "repeat" = 8, "radius" = 24, "falloff" = 2),
		list("size" = 4, "repeat" = 8, "radius" = 24, "falloff" = 0.5),
		list("size" = 4, "repeat" = 4, "radius" = 24, "falloff" = 1),
		list("size" = 4, "repeat" = 16, "radius" = 24, "falloff" = 1),
		list("size" = 4, "repeat" = 8, "radius" = 12, "falloff" = 1),
		list("size" = 4, "repeat" = 8, "radius" = 40, "falloff" = 1),
		list("size" = -4, "repeat" = 8, "radius" = 24, "falloff" = 1),
		list("size" = 8, "repeat" = 8, "radius" = 24, "falloff" = 1),
		list("size" = 4, "repeat" = 8, "radius" = 24, "falloff" = 1, "x" = 8, "y" = -6),
		list("size" = 4, "repeat" = 8, "radius" = 24, "falloff" = 1, "flags" = WAVE_BOUNDED),
		list(),
		list("radius" = 16),
		list("radius" = 16, "size" = 2, "flags" = WAVE_BOUNDED),
		list("size" = 2, "repeat" = 8, "radius" = 24, "falloff" = 1),
		list("size" = 4, "repeat" = 8, "radius" = 40, "falloff" = 1, "flags" = WAVE_BOUNDED))

/mob/Login()
	..()
	loc = locate(10, 6, 1)
	var/list/cells = ripple_cells()
	for(var/i in 0 to cells.len - 1)
		var/obj/cell/C = new(locate(2 + 3 * (i % 6), 10 - 3 * round(i / 6), 1))
		C.name = "cell[i]"
		var/list/p = cells[i + 1]
		if(!p)
			continue
		var/list/fargs = p.Copy()
		fargs["type"] = "ripple"
#ifdef ANIM
		fargs["radius"] = 0
		fargs["size"] = 2
		C.filters = filter(arglist(fargs))
		C.stasis_anim()
#else
		C.filters = filter(arglist(fargs))
#endif
	// Two ripples on one atom
	var/obj/cell/T = new(locate(2, 1, 1))
	T.name = "cell18"
	T.filters = list(filter(type = "ripple", size = 4, repeat = 8, radius = 24, falloff = 1), filter(type = "ripple", size = 3, repeat = 6, radius = 12, x = 10, y = 10))
