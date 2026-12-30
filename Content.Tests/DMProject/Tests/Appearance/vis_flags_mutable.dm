/mutable_appearance/preset
	vis_flags = VIS_HIDE
	layer = 7

/proc/RunTest()
	var/mutable_appearance/MA = new
	ASSERT(MA.vis_flags == 0)
	MA.vis_flags = VIS_INHERIT_PLANE | VIS_INHERIT_ID
	ASSERT(MA.vis_flags == 48)
	ASSERT(!("vis_flags" in MA.vars))
	ASSERT(MA.vars["vis_flags"] == 48)

	var/obj/O = new
	O.appearance = MA
	ASSERT(O.vis_flags == 48)

	// Images don't have the var, but it can be set through their appearance
	var/image/I = image(null)
	I:vis_flags = VIS_HIDE
	O.appearance = I
	ASSERT(O.vis_flags == VIS_HIDE)

	// new() ignores what the type sets
	var/mutable_appearance/preset/P = new
	ASSERT(P.vis_flags == 0)
	ASSERT(P.layer == FLOAT_LAYER)
	ASSERT(initial(P.vis_flags) == VIS_HIDE)

	var/threw = FALSE
	try
		animate(O, vis_flags = 1, alpha = 5, time = 1)
	catch
		threw = TRUE
	ASSERT(threw)
	ASSERT(O.vis_flags == VIS_HIDE)
	ASSERT(O.alpha == 255)
