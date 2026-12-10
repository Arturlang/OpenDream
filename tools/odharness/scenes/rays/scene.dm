// TG-11: filter(type = "rays"). 30 cells 96 px apart on black: cell 0 an unfiltered grad.dmi icon (the place
// marker), the rest a clear 64x64 icon (or grad, or a 32 px icon) with rays, parameters varied and still.
// -D ANIM: offset animated as tg's supermatter (0 to 10 in 10 s, loop). Client cases "rays" and "raysanim".
// Measurement only: -D SWEEP_* (one var over cells 1-29, -D THRESHOLD0 too), -D PERF_* (200 animated atoms).
/world
	view = "19x15"
	maxx = 19
	maxy = 15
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
	icon_state = "clear"

// One var swept over cells 1-29, size 32 (measurement: -D SWEEP_DENSITY, SWEEP_OFFSET, SWEEP_THRESHOLD, SWEEP_FACTOR)
/proc/sweep(name, list/values)
	. = list(null)
	for(var/v in values)
		var/list/l = list("size" = 32)
#ifdef THRESHOLD0
		l["threshold"] = 0
#endif
		l[name] = v
		. += list(l)

/proc/rays_cells()
#ifdef SWEEP_DENSITY
	return sweep("density", list(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 24, 28, 32, 40, 48, 64, 0.5, 9.5))
#endif
#ifdef SWEEP_OFFSET
	return sweep("offset", list(0, 0.02, 0.05, 0.1, 0.15, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1, 1.25, 1.5, 2, 3, 4, 5, 10, 20, 100, -0.5, -1, 0.01, 0.03, 0.07, 0.12))
#endif
#ifdef SWEEP_THRESHOLD
	return sweep("threshold", list(0, 0.05, 0.1, 0.15, 0.2, 0.25, 0.3, 0.35, 0.4, 0.45, 0.5, 0.55, 0.6, 0.65, 0.7, 0.75, 0.8, 0.85, 0.9, 0.95, 1, -0.5, 1.5, 0.48, 0.52, 0.46, 0.54, 0.44, 0.56))
#endif
#ifdef SWEEP_FACTOR
	return sweep("factor", list(0, 0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1, 1.5, 2, 3, 5, 10, 15, -0.5, -1, 0.05, 0.15, 0.25, 20, 50, 100, 0.01, 0.02, 0.03, 0.04))
#endif
	return list(
		null,
		list(),
		list("size" = 32),
		list("size" = 32, "density" = 4),
		list("size" = 32, "density" = 20),
		list("size" = 32, "threshold" = 0.2),
		list("size" = 32, "threshold" = 0.8),
		list("size" = 32, "factor" = 0.5),
		list("size" = 32, "factor" = 1),
		list("size" = 32, "offset" = 1),
		list("size" = 32, "offset" = 2.5),
		list("size" = 32, "color" = "#FF0000"),
		list("size" = 32, "color" = "#00FF0080"),
		list("size" = 32, "x" = 8, "y" = -6),
		list("size" = 32, "flags" = FILTER_OVERLAY, "grad" = 1),
		list("size" = 32, "flags" = FILTER_UNDERLAY, "grad" = 1),
		list("size" = 32, "grad" = 1),
		list("y" = 14, "size" = 40, "density" = 4, "color" = "#FF6666", "factor" = 15, "flags" = FILTER_OVERLAY),
		list("size" = 32, "small" = 1),
		list("size" = 32, "offset" = 0.1),
		list("size" = 32, "offset" = 0.2),
		list("size" = 32, "offset" = 0.5),
		list("size" = 32, "offset" = 10),
		list("size" = 32, "threshold" = 0),
		list("size" = 32, "threshold" = 1),
		list("size" = 32, "factor" = 15),
		list("size" = 44),
		list("size" = 32, "density" = 1),
		list("size" = 32, "density" = 40),
		list("size" = 32, "flags" = 0, "grad" = 1))

// -D PERF_RAYS / PERF_RIPPLE / PERF_WAVE: 200 32 px atoms, each with that filter animated, nothing else (cost a frame)
/proc/perf_cells()
	for(var/i in 0 to 199)
		var/obj/O = new(locate(1 + (i % 19), 1 + round(i / 19), 1))
		O.icon = 'small.dmi'
		O.icon_state = "grey"
#ifdef PERF_RAYS
		O.filters = filter(type = "rays", size = 32)
		animate(O.filters[1], offset = 10, time = 100, loop = -1)
		animate(offset = 0, time = 0)
#endif
#ifdef PERF_RIPPLE
		O.filters = filter(type = "ripple", size = 2, radius = 0, flags = WAVE_BOUNDED)
		animate(O.filters[1], radius = 0, time = 2, size = 2, easing = JUMP_EASING, loop = -1, flags = ANIMATION_PARALLEL)
		animate(radius = 32, time = 15, size = 0)
#endif
#ifdef PERF_WAVE
		O.filters = filter(type = "wave", x = 4, size = 2)
		animate(O.filters[1], offset = 10, time = 100, loop = -1)
		animate(offset = 0, time = 0)
#endif

/mob/Login()
	..()
	loc = locate(10, 8, 1)
#if defined(PERF_RAYS) || defined(PERF_RIPPLE) || defined(PERF_WAVE)
	perf_cells()
	return
#endif
	var/list/cells = rays_cells()
	for(var/i in 0 to cells.len - 1)
		var/obj/cell/C = new(locate(2 + 3 * (i % 6), 13 - 3 * round(i / 6), 1))
		C.name = "cell[i]"
		var/list/p = cells[i + 1]
		if(!p)
			C.icon_state = "grad"
			continue
		var/list/fargs = p.Copy()
		if(fargs["grad"])
			C.icon_state = "grad"
			fargs -= "grad"
		if(fargs["small"])
			C.icon = 'small.dmi'
			C.pixel_x = 16
			C.pixel_y = 16
			fargs -= "small"
		fargs["type"] = "rays"
		C.filters = filter(arglist(fargs))
#ifdef ANIM
		var/F = C.filters[1]
		animate(F, offset = 10, time = 100, loop = -1)
		animate(offset = 0, time = 0)
#endif
