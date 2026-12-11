// OpenDream only (PERF-11, engine lighting step 2): od_lumcount(), the server's light level of a turf from the
// od_set_light() sources, against /tg/'s get_static_lumcount(0, 1) worked out in DM by tg's own corner maths
// (lighting_source.dm: view(ceil(range)) of the source turf, corners of seen clear turfs, falloff, power, colour;
// lighting_turf.dm: r + g + b of the 4 corners / 12, raw). Golden written by hand: no turf differs at any step.
// Steps: lamps (an obj, a turf, a negative one, colours), a wall built, a lamp moved (counts from the next tick, as
// tg's SSlighting), a lamp in a crate (its light from the crate's turf, tg's top atom), a light removed, a lamp deleted.

#define CLAMP01(x) max(0, min(1, x))

/turf/wall
	opacity = 1

/obj/lamp
	var/range = 0
	var/power = 0
	var/lcolor = "#FFFFFF"

/obj/crate

var/list/lamps = list()
var/list/turf_lights = list() // turf -> list(range, power, colour)
var/list/corner_lum

/proc/set_lamp(obj/lamp/L, range, power, lcolor)
	L.range = range
	L.power = power
	L.lcolor = lcolor
	od_set_light(L, range, power, lcolor)

/proc/add_source(turf/S, range, power, lcolor)
	if(!S || !range || !power)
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

/proc/top_turf(atom/A)
	while(A && !isturf(A))
		A = A.loc
	return A

/proc/reference()
	corner_lum = list()
	for(var/obj/lamp/L in lamps)
		if(L.range && L.power)
			add_source(top_turf(L), L.range, L.power, L.lcolor)
	for(var/turf/T in turf_lights)
		var/list/l = turf_lights[T]
		add_source(T, l[1], l[2], l[3])

/proc/ref_lum(turf/T)
	var/total = 0
	for(var/c in 0 to 3)
		var/list/lum = corner_lum["[T.x + (c & 1)],[T.y + (c >> 1)]"]
		if(lum)
			total += lum[1] + lum[2] + lum[3]
	return total / 12

/proc/check(step)
	reference()
	var/bad = 0
	var/lit = 0
	var/first
	for(var/turf/T in world)
		var/want = ref_lum(T)
		var/got = od_lumcount(T)
		if(abs(want - got) > 1e-4)
			bad++
			if(!first)
				first = "[T.x],[T.y] od [got] tg [want]"
		if(got > 0.01)
			lit++
	regress_log("[step] differ", bad)
	regress_log("[step] lit", lit > 0)
	if(first)
		regress_log("[step] first", first)

/proc/regress_run()
	var/obj/lamp/white = new(locate(3, 3, 1))
	var/obj/lamp/orange = new(locate(7, 7, 1))
	var/obj/lamp/neg = new(locate(8, 6, 1))
	lamps += white
	lamps += orange
	lamps += neg
	set_lamp(white, 4, 1, "#FFFFFF")
	set_lamp(orange, 5, 1.5, "#FF8000")
	set_lamp(neg, 3, -1, "#FFFFFF")
	var/turf/blue = locate(6, 2, 1)
	turf_lights[blue] = list(3, 1, "#4060FF")
	od_set_light(blue, 3, 1, "#4060FF")
	check("lamps")
	// An atom on a turf gives its turf's level; off the map null
	regress_log("lamps atom", od_lumcount(white) == od_lumcount(white.loc))
	regress_log("lamps nowhere", isnull(od_lumcount(new /obj/crate)))
	for(var/y in 2 to 5)
		new /turf/wall(locate(5, y, 1))
	check("wall")
	white.loc = locate(2, 7, 1)
	sleep(1)
	check("moved")
	var/obj/crate/C = new(locate(4, 8, 1))
	white.loc = C
	sleep(1)
	check("crate")
	set_lamp(orange, 0, 0, "#FFFFFF")
	check("removed")
	lamps -= neg
	del(neg)
	sleep(1)
	check("deleted")
