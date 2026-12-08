// TG-4: tg's add_filter() keeps its filter objects in a list and sets filters = that list after each change.
// Each set keeps every filter, and the objects in the list stay usable.
/proc/RunTest()
	var/obj/O = new
	var/list/cache = list()
	cache += filter(type = "alpha", render_source = "*mask", flags = MASK_INVERSE, name = "emissives")
	O.filters = cache
	cache += filter(type = "color", color = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, -0.1,-0.1,-0.1,0), name = "cutdown")
	O.filters = cache
	cache += filter(type = "color", color = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, 0.1,0.1,0.1,0), name = "cutup")
	O.filters = cache
	O.filters = cache
	ASSERT(length(O.filters) == 3)
	ASSERT(O.filters[1]:name == "emissives")
	ASSERT(O.filters[3]:name == "cutup")
	ASSERT(cache[1] != null)
	ASSERT(cache[1]:name == "emissives")

	var/obj/B = new
	B.filters = cache
	ASSERT(length(B.filters) == 3)

	var/image/I = image(null)
	var/list/l = list(filter(type = "blur", size = 1))
	I.filters = l
	I.filters = l
	ASSERT(length(I.filters) == 1)
