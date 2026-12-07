// A made icon's file has its data when something reads it: length(), md5(), fcopy() to a file and back.
// OD makes the PNG of a made icon only when it is first needed.

/proc/RunTest()
	var/icon/I = icon('transform_states.dmi', "grad")
	I.Blend(rgb(10, 200, 30), ICON_ADD)
	var/f = fcopy_rsc(I)
	ASSERT(isfile(f))
	ASSERT(length(f) > 0)
	// The same pixels give the same file
	var/icon/J = icon('transform_states.dmi', "grad")
	J.Blend(rgb(10, 200, 30), ICON_ADD)
	ASSERT(md5(fcopy_rsc(J)) == md5(f))
	// Written to a file and read back, the pixels are the same
	fdel("made_icon_test.dmi")
	ASSERT(fcopy(f, "made_icon_test.dmi"))
	var/icon/K = icon(file("made_icon_test.dmi"))
	for(var/y in 1 to 32 step 5)
		for(var/x in 1 to 32 step 5)
			if(K.GetPixel(x, y) != I.GetPixel(x, y))
				CRASH("[x],[y]: [K.GetPixel(x, y)] != [I.GetPixel(x, y)]")
	fdel("made_icon_test.dmi")
