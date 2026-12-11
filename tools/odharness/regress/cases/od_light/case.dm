// OpenDream only (PERF-11, engine lighting step 2): od_lumcount(), the server's light level of a turf from the
// od_set_light() sources, against /tg/'s get_static_lumcount(0, 1) worked out in DM by tg's own corner maths
// (lighting_source.dm: view(ceil(range)) of the source turf, corners of seen clear turfs, falloff, power, colour;
// lighting_turf.dm: r + g + b of the 4 corners / 12, raw). Golden written by hand: no turf differs at any step.
// Steps: lamps (an obj, a turf, a negative one, colours), a wall built, a lamp moved (counts from the next tick, as
// tg's SSlighting), a lamp in a crate (its light from the crate's turf, tg's top atom), in a crate in a crate (no
// light), a light removed, a lamp deleted. Since step 3: a lamp half a tile off its turf (wall lights), a 90 degree fan
// facing east (tg's light_angle), a lamp whose light the game put on another turf (Turf argument, tg's source_turf).

#define CLAMP01(x) max(0, min(1, x))

/turf/wall
	opacity = 1

/obj/lamp
	var/range = 0
	var/power = 0
	var/lcolor = "#FFFFFF"
	var/offx = 0
	var/offy = 0
	var/angle = 360
	var/ldir = NORTH
	var/turf/pinned

/obj/crate

var/list/lamps = list()
var/list/turf_lights = list() // turf -> list(range, power, colour)
var/list/corner_lum

/proc/set_lamp(obj/lamp/L, range, power, lcolor)
	L.range = range
	L.power = power
	L.lcolor = lcolor
	od_set_light(L, range, power, lcolor, 1, L.angle, L.ldir, L.offx, L.offy, L.pinned)

/proc/dir_angle(d)
	switch(d)
		if(NORTH)
			return 0
		if(EAST)
			return 90
		if(SOUTH)
			return 180
		if(WEST)
			return 270
	return 0

// tg's falloff_at_coord
/proc/falloff(x, y, range, angle, dirangle)
	var/m = 1 - CLAMP01(sqrt(x * x + y * y + 1) / max(1, range))
	if(angle >= 360 || angle <= 0)
		return m
	var/a
	if(!y)
		a = (x >= 0) ? 90 : 270
	else
		a = arctan(x / y)
		if(y < 0)
			a += 180
		else if(x < 0)
			a += 360
	var/d = abs(dirangle - a)
	if(d > 180)
		d = 180 - (d - 180)
	return max(m * (1 - max(d - (angle / 2), 0) / 30), 0)

/proc/add_source(turf/S, range, power, lcolor, offx = 0, offy = 0, angle = 360, dirangle = 0)
	if(!S || !range || !power)
		return
	var/list/rgb = rgb2num(lcolor)
	var/list/seen = list()
	var/vo = max(ceil(abs(offx)), ceil(abs(offy)))
	for(var/turf/T in view(ceil(range + vo), S))
		if(T.opacity)
			continue
		for(var/c in 0 to 3)
			var/cx = T.x + (c & 1)
			var/cy = T.y + (c >> 1)
			var/key = "[cx],[cy]"
			if(seen[key])
				continue
			seen[key] = 1
			var/f = falloff(cx - 0.5 - S.x - offx, cy - 0.5 - S.y - offy, range, angle, dirangle) * power
			var/list/lum = corner_lum[key]
			if(!lum)
				lum = list(0, 0, 0)
				corner_lum[key] = lum
			lum[1] += f * rgb[1] / 255
			lum[2] += f * rgb[2] / 255
			lum[3] += f * rgb[3] / 255

// tg's top atom: the lamp's turf, or the turf of the movable holding it; deeper: no light
/proc/top_turf(atom/A)
	if(isturf(A.loc))
		return A.loc
	if(A.loc && isturf(A.loc.loc))
		return A.loc.loc
	return null

/proc/reference()
	corner_lum = list()
	for(var/obj/lamp/L in lamps)
		if(L.range && L.power)
			add_source(L.pinned || top_turf(L), L.range, L.power, L.lcolor, L.offx, L.offy, L.angle, dir_angle(L.ldir))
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
	var/obj/crate/outer = new(locate(4, 8, 1))
	C.loc = outer
	sleep(1)
	check("nested")
	var/obj/lamp/wall_lamp = new(locate(8, 8, 1))
	wall_lamp.offy = 0.5
	wall_lamp.offx = -0.3
	lamps += wall_lamp
	set_lamp(wall_lamp, 3, 1, "#FFE0A0")
	var/obj/lamp/fan = new(locate(2, 9, 1))
	fan.angle = 90
	fan.ldir = EAST
	lamps += fan
	set_lamp(fan, 5, 1, "#FFFFFF")
	var/obj/lamp/far = new(locate(9, 2, 1))
	far.pinned = locate(8, 3, 1)
	lamps += far
	set_lamp(far, 2, 1, "#A0FFA0")
	check("offset fan pinned")
