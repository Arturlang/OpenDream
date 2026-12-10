// A new map level of 40,000 turfs: bytes allocated per turf (__od_gc_stats() item 8). OD made a contents list
// object (with a \ref id) and a movables list for every turf; /tg/ has 780,000 turfs (PERF-12: ~100 MB).
// The contents list must still work when read: empty, then with a movable, then by index and assignment.

/proc/RunTest()
	world.maxx = 10
	world.maxy = 10
	world.maxz = 1
	__od_gc_stats()
	world.maxx = 200
	world.maxy = 200
	var/bytes = __od_gc_stats()[8]
	var/per_turf = bytes / (200 * 200 - 100)
	world.log << "bytes per turf: [per_turf]"
	// 486 before (a contents list and a movables list for each turf), 324 after
	ASSERT(per_turf < 400)

	var/turf/T = locate(150, 150, 1)
	ASSERT(T.contents.len == 0)
	var/obj/O = new(T)
	ASSERT(T.contents.len == 1 && T.contents[1] == O && (O in T))
	var/turf/U = locate(151, 150, 1)
	U.contents = list(O)
	ASSERT(O.loc == U && length(T.contents) == 0 && length(U.contents) == 1)
	world.maxx = 10
	world.maxy = 10
