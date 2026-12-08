// A blend source in a large file (1100x1100 atlas, four 550x550 states): OD reads its rows in place.
// Each pixel of the file differs by x (period 7), y (period 13) and state. Expected digests are from BYOND 516.1686.

/proc/blend_large_digest(icon/I)
	var/list/out = list("[I.Width()]x[I.Height()]")
	for(var/y in 1 to I.Height())
		for(var/x in 1 to I.Width())
			out += "[I.GetPixel(x, y)]"
	return md5(jointext(out, ","))

/proc/RunTest()
	var/list/results = list()
	// The fourth state is at 550,550 in the file: the blend reads rows and columns from there
	for(var/state in list("s1", "s4"))
		var/icon/A = icon('transform_states.dmi', "solid")
		A.Blend(icon('big_source.dmi', state), ICON_OVERLAY, -3, -5)
		results += blend_large_digest(A)
	// The file itself as the source: its default (first) state
	var/icon/B = icon('transform_states.dmi', "solid")
	B.Blend('big_source.dmi', ICON_MULTIPLY)
	results += blend_large_digest(B)
	var/got = jointext(results, " ")
	var/expected = "13d930f62e8f796db30d4f9e61765831 56db2439d8f2550e688a1b90f378cd41 7be71a0443a62c5dfa7a0e572e93ba78"
	if(got != expected)
		CRASH("got [got]")
