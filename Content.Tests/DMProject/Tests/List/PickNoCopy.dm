// pick(L) of a plain list gives one of its items and does not copy the list (OD copied it for each pick: PERF-12).
// __od_gc_stats() item 8: bytes allocated since the last call.

/proc/RunTest()
	var/list/L = list()
	for(var/i in 1 to 1000)
		L += i
	var/list/seen = list()
	for(var/i in 1 to 200)
		var/v = pick(L)
		ASSERT(isnum(v) && v >= 1 && v <= 1000)
		seen["[v]"] = TRUE
	ASSERT(length(seen) > 50)

	var/list/O = list(new /datum, new /datum)
	var/datum/D = pick(O)
	ASSERT(D == O[1] || D == O[2])

	__od_gc_stats()
	for(var/i in 1 to 100)
		pick(L)
	var/bytes = __od_gc_stats()[8]
	// A copy a pick: 100 x 16 KB
	ASSERT(bytes < 200000)
