// filters can be read from a bare appearance (atom.appearance, overlays[i]), as in BYOND.
// The tests have no appearance system, so overlays are in the parity suite (appbare.*).
/proc/RunTest()
	world.maxx = 1
	world.maxy = 1
	world.maxz = 1
	var/obj/O = new(locate(1, 1, 1))
	O.filters = list(filter(type = "blur", size = 2, name = "b"), filter(type = "drop_shadow", x = 3, name = "ds"))

	// A for loop over an atom's filters gets live filter objects
	var/list/types = list()
	for(var/G in O.filters)
		types += G:type
	ASSERT(types ~= list("blur", "drop_shadow"))

	var/A = O.appearance
	var/list/L = A:filters
	ASSERT(islist(L))
	ASSERT(L.len == 2)
	var/F = L[1]
	ASSERT(F:type == "blur")
	ASSERT(F:size == 2)
	F = L["ds"]
	ASSERT(F:x == 3)
	ASSERT(isnull(L["none"]))
	ASSERT(A:type == /image)

	// The list and its filters do not change
	L += filter(type = "blur", size = 5)
	ASSERT(length(A:filters) == 2)
	F = L[1]
	F:size = 9
	ASSERT(F:size == 2)

	var/err = FALSE
	try
		A:filters = null
	catch
		err = TRUE
	ASSERT(err)

	// A mutable_appearance keeps its filters in its appearance
	var/mutable_appearance/M = new()
	M.filters += filter(type = "blur", size = 4)
	ASSERT(length(M.filters) == 1)
	var/B = M.appearance
	ASSERT(length(B:filters) == 1)
	M.filters = null
	ASSERT(length(M.filters) == 0)
