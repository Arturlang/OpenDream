// OpenDream only (PERF-11, engine lighting, multi-z): od_lumcount() with light between levels (od_light_zlink,
// od_light_zopen) against /tg/'s get_static_lumcount(0, 1) worked out in DM by tg's own maths (lighting_source.dm
// impacted_corners, multi-z part: down through transparent turfs onto clear turfs, up onto transparent clear turfs;
// falloff_at_coord with z: sqrt(x^2 + y^2 + z^2 + height)). Levels 1 < 2 < 3, all linked. Golden written by hand: no
// turf differs at any step.

#define CLAMP01(x) max(0, min(1, x))

/turf/wall
	opacity = 1

/obj/lamp

var/list/lamps = list() // lamp -> list(range, power, colour)
var/list/open_turfs = list() // "x,y,z" -> 1
var/list/linked = list(0, 1, 1) // level z has level z - 1 below it
var/list/corner_lum

/proc/set_lamp(obj/lamp/L, range, power, lcolor)
	lamps[L] = list(range, power, lcolor)
	od_set_light(L, range, power, lcolor)

/proc/set_open(turf/T, open)
	if(open)
		open_turfs["[T.x],[T.y],[T.z]"] = 1
	else
		open_turfs -= "[T.x],[T.y],[T.z]"
	od_light_zopen(T, open)

/proc/is_open(turf/T)
	return T && open_turfs["[T.x],[T.y],[T.z]"]

/proc/below(turf/T)
	return linked[T.z] ? locate(T.x, T.y, T.z - 1) : null

/proc/above(turf/T)
	return (T.z < world.maxz && linked[T.z + 1]) ? locate(T.x, T.y, T.z + 1) : null

/proc/falloff(x, y, z, range)
	return 1 - CLAMP01(sqrt(x * x + y * y + z * z + 1) / max(1, range))

/proc/insert_corners(list/corners, turf/T)
	for(var/c in 0 to 3)
		corners["[T.x + (c & 1)],[T.y + (c >> 1)],[T.z]"] = 1

/proc/add_source(turf/S, range, power, lcolor)
	var/list/rgb = rgb2num(lcolor)
	var/list/corners = list()
	for(var/turf/T in view(ceil(range), S))
		if(T.opacity || T.z != S.z)
			continue
		insert_corners(corners, T)
		var/turf/prev = T
		var/turf/down = below(T)
		while(down)
			if(!is_open(prev) || down.opacity)
				break
			insert_corners(corners, down)
			prev = down
			down = below(down)
		var/turf/up = above(T)
		while(up)
			if(!is_open(up) || up.opacity)
				break
			insert_corners(corners, up)
			up = above(up)
	for(var/key in corners)
		var/list/p = splittext(key, ",")
		var/cx = text2num(p[1])
		var/cy = text2num(p[2])
		var/cz = text2num(p[3])
		var/f = falloff(cx - 0.5 - S.x, cy - 0.5 - S.y, cz - S.z, range) * power
		var/list/lum = corner_lum[key]
		if(!lum)
			lum = list(0, 0, 0)
			corner_lum[key] = lum
		lum[1] += f * rgb[1] / 255
		lum[2] += f * rgb[2] / 255
		lum[3] += f * rgb[3] / 255

/proc/ref_lum(turf/T)
	var/total = 0
	for(var/c in 0 to 3)
		var/list/lum = corner_lum["[T.x + (c & 1)],[T.y + (c >> 1)],[T.z]"]
		if(lum)
			total += lum[1] + lum[2] + lum[3]
	return total / 12

/proc/check(step)
	corner_lum = list()
	for(var/obj/lamp/L in lamps)
		var/list/l = lamps[L]
		if(l[1] && l[2] && isturf(L.loc))
			add_source(L.loc, l[1], l[2], l[3])
	var/bad = 0
	var/lit1 = 0
	var/first
	for(var/turf/T in world)
		var/want = ref_lum(T)
		var/got = od_lumcount(T)
		if(abs(want - got) > 1e-4)
			bad++
			if(!first)
				first = "[T.x],[T.y],[T.z] od [got] tg [want]"
		if(want > 0.01 && T.z == 1)
			lit1++
	regress_log("[step] differ", bad)
	regress_log("[step] level 1 lit", lit1 > 0)
	if(first)
		regress_log("[step] first", first)

/proc/regress_run()
	world.maxz = 3
	od_light_zlink(2, 1)
	od_light_zlink(3, 1)
	var/obj/lamp/lamp = new(locate(5, 5, 2))
	set_lamp(lamp, 4, 1, "#FFC080")
	// A hole by the lamp: light goes down onto level 1
	set_open(locate(6, 5, 2), 1)
	set_open(locate(5, 7, 2), 1)
	check("down")
	// A wall under one hole: that turf takes none
	new /turf/wall(locate(6, 5, 1))
	check("wall below")
	// Open turfs above the lamp's level: light goes up onto them
	set_open(locate(4, 5, 3), 1)
	set_open(locate(6, 6, 3), 1)
	check("up")
	// Two levels down: level 3 and level 2 open at 3,3; a lamp on 3
	var/obj/lamp/high = new(locate(3, 4, 3))
	set_lamp(high, 4, 1.5, "#80A0FF")
	set_open(locate(3, 3, 3), 1)
	set_open(locate(3, 3, 2), 1)
	check("two down")
	// A hole closed again
	set_open(locate(5, 7, 2), 0)
	check("closed")
	// Level 2 not linked to level 1 any more
	linked[2] = 0
	od_light_zlink(2, 0)
	check("unlinked")
