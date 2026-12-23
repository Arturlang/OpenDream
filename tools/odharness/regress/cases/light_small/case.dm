// /tg/'s light per turf for a single lamp, using the math from lighting_source.dm. Also the reference for lightsmall.
#define CLAMP01(x) max(0, min(1, x))

// name, range, power, how far a wall light is shifted up from the center of its turf
var/list/small_lamps = list(
	list("switch", 1.4, 1, 0),
	list("airalarm", 1.5, 1, 0),
	list("display", 1.5, 0.7, 0),
	list("firealarm", 1.6, 1, 0),
	list("firealarm_hung", 1.6, 1, 0.5),
	list("firealarm_on", 2.5, 1.5, 0),
	list("r3", 3, 1, 0),
	list("r5", 5, 1, 0),
	list("r7", 7, 0.8, 0))

/proc/regress_run()
	world.maxx = 15
	world.maxy = 15
	var/turf/S = locate(8, 8, 1)
	for(var/list/L in small_lamps)
		var/range = L[2]
		var/list/lum = list()
		for(var/turf/T in view(ceil(range + ceil(L[4])), S))
			for(var/c in 0 to 3)
				var/cx = T.x + (c & 1)
				var/cy = T.y + (c >> 1)
				var/dx = cx - 0.5 - S.x
				var/dy = cy - 0.5 - S.y - L[4]
				var/f = (1 - CLAMP01(sqrt(dx * dx + dy * dy + 1) / max(1, range))) * L[3]
				lum["[cx],[cy]"] = round(min(f, 1), 1 / 64)
		for(var/y in 15 to 1 step -1)
			var/list/row = list()
			for(var/x in 1 to 15)
				row += round((lum["[x],[y]"] + lum["[x + 1],[y]"] + lum["[x],[y + 1]"] + lum["[x + 1],[y + 1]"]) / 4 * 1000)
			regress_log("[L[1]] [y]", jointext(row, " "))
