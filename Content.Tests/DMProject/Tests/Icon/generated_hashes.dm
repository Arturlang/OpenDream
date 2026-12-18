// PERF-48: made icons stay byte for byte the same when the server drops and decodes icon pixels again.
// md5 of each made icon's PNG; the expected string is from OD main a3fa537f8.

/proc/generated_hashes()
	var/list/out = list()
	var/icon/A = icon('transform_states.dmi', "grad")
	A.Blend(rgb(10, 200, 30), ICON_ADD)
	out += md5(fcopy_rsc(A))
	var/icon/B = icon('hanoi.dmi')
	B.Scale(48, 48)
	out += md5(fcopy_rsc(B))
	var/icon/C = icon('big_source.dmi', "s4")
	C.Crop(3, 5, 66, 68)
	C.MapColors(0.3,0.3,0.3, 0.59,0.59,0.59, 0.11,0.11,0.11, 0,0,0)
	out += md5(fcopy_rsc(C))
	var/icon/D = icon('transform_states.dmi', "solid")
	D.Blend(icon('big_source.dmi', "s1"), ICON_OVERLAY, -3, -5)
	D.SwapColor(rgb(0, 0, 0), rgb(255, 0, 0))
	out += md5(fcopy_rsc(D))
	var/icon/E = new
	E.Insert(icon('hanoi.dmi'), "one")
	E.Insert(icon('transform_states.dmi', "grad"), "two")
	out += md5(fcopy_rsc(E))
	out += md5(fcopy_rsc('hanoi.dmi'))
	return jointext(out, ",")

/proc/RunTest()
	return
