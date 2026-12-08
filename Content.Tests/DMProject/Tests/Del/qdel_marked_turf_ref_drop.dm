// NOBYOND
// T7 (TGMC TAD landing): the shuttle docker makes images at the eye's turf and moves them to the landing tiles.
// Then ChangeTurf does qdel(src) (gc_destroyed set) and new path(src). The turf must stay: a turf is never deleted.
/turf
	var/gc_destroyed
	var/note

/turf/qdel_turf_a

/turf/proc/change_turf(path)
	gc_destroyed = 1
	var/turf/W = new path(src)
	return W

/proc/RunTest()
	world.maxx = 2
	world.maxy = 1
	world.maxz = 1

	var/turf/T = locate(1, 1, 1)
	var/turf/away = locate(2, 1, 1)
	var/list/images = list()
	for(var/i in 1 to refcount(T) - 1)
		var/image/I = image(null, T, "blue")
		I.loc = away
		images += I

	T.gc_destroyed = 1
	T = null
	T = locate(1, 1, 1)
	T.note = "still here"
	ASSERT(T.note == "still here")
	T.gc_destroyed = null

	var/turf/W = T.change_turf(/turf/qdel_turf_a)
	T = null
	W = null
	W = locate(1, 1, 1)
	ASSERT(W.type == /turf/qdel_turf_a)
	W.note = "changed"
	ASSERT(W.note == "changed")
	ASSERT(isnull(W.gc_destroyed))
