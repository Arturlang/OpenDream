// new /mutable_appearance() is on plane 0; from an image or text it keeps FLOAT_PLANE. Values from BYOND 516.1686.
/obj/map_plane3
	plane = 3

/proc/RunTest()
	var/mutable_appearance/M = new
	ASSERT(M.plane == 0)
	ASSERT(M.layer == FLOAT_LAYER)
	ASSERT(initial(M.plane) == FLOAT_PLANE)
	var/mutable_appearance/N = new(null)
	ASSERT(N.plane == 0)
	var/image/I = new
	ASSERT(I.plane == FLOAT_PLANE)
	var/mutable_appearance/M2 = new(I)
	ASSERT(M2.plane == FLOAT_PLANE)
	var/mutable_appearance/M3 = new(new /obj/map_plane3)
	ASSERT(M3.plane == 3)
	var/mutable_appearance/S = new("st")
	ASSERT(S.plane == FLOAT_PLANE)
	// The overlay keeps plane 0 too (parity vars overlays.*); the test runner has no appearance system for overlays
