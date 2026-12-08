// TG-4 (/tg/: space black, no parallax): tg's add_filter keeps its filter objects in a list (filter_cache) and sets
// atom.filters = filter_cache after each change. OD let go of a ref to each filter object it read from the list, so
// the objects in filter_cache were deleted and the next assignment dropped them: the lighting plate kept only its
// last filter (no emissive mask), the emissive plate none.
/obj/thing
	icon = null

/proc/names(atom/A)
	var/list/o = list()
	for(var/f in A.filters)
		o += "[f:name]"
	return "[length(A.filters)]:[jointext(o, ",")]"

/proc/regress_run()
	var/obj/thing/A = new(locate(1, 1, 1))
	var/list/cache = list()
	cache += filter(type = "alpha", render_source = "*mask", flags = MASK_INVERSE, name = "emissives")
	A.filters = cache
	regress_log("one", names(A))
	cache += filter(type = "color", color = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, -0.1,-0.1,-0.1,0), name = "cutdown")
	A.filters = cache
	regress_log("two", names(A))
	cache += filter(type = "color", color = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, 0.1,0.1,0.1,0), name = "cutup")
	A.filters = cache
	regress_log("three", names(A))
	A.filters = cache
	regress_log("again", names(A))
	regress_log("cache", "[length(cache)] [cache[1] ? "kept" : "null"]")
	// A list of filter objects on a second atom: both keep all
	var/obj/thing/B = new(locate(2, 1, 1))
	B.filters = cache
	regress_log("other", names(B))
	regress_log("first_again", names(A))
	var/list/l2 = list(filter(type = "blur", size = 1, name = "b"))
	var/image/I = image(null)
	I.filters = l2
	I.filters = l2
	regress_log("image", "[length(I.filters)]")
