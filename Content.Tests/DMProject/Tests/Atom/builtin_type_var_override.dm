// A game's override of a var on a built-in type wins over DMStandard's own override of it
// (TGMC: /area layer = AREA_LAYER; OD kept /area's layer 1, /turf's layer 2, /mob's density 1)
/turf
	layer = 10002

/area
	layer = 50
	luminosity = 0

/mob
	density = 0

/proc/RunTest()
	ASSERT(initial(/turf::layer) == 10002)
	ASSERT(initial(/area::layer) == 50)
	ASSERT(initial(/area::luminosity) == 0)
	ASSERT(initial(/mob::density) == 0)
	var/mob/M = new
	ASSERT(M.density == 0)
