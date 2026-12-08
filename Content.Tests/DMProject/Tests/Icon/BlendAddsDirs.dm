// T65 (TGMC hair gradient): a Blend() whose source has more dirs gives the icon those dirs. As BYOND 516.1686,
// each new dir starts as a copy of the icon's south frame. OD made it empty: TGMC's 1-dir gradient blended with
// 4-dir hair (ICON_ADD) was clear on north, east and west, so the gradient showed facing south only.

/proc/blend_dirs_same(icon/A, adir, icon/B)
	for(var/y in 1 to 32)
		for(var/x in 1 to 32)
			if(A.GetPixel(x, y, dir = adir) != B.GetPixel(x, y))
				return FALSE
	return TRUE

/proc/RunTest()
	// 1 dir onto which 4 dirs are added (TGMC: grad_s.Blend(hair_s, ICON_ADD))
	var/icon/A = icon('transform_states.dmi', "grad")
	A.Blend(icon('transform_states.dmi', "dirs4"), ICON_ADD)
	for(var/d in list(SOUTH, NORTH, EAST, WEST))
		var/icon/want = icon('transform_states.dmi', "grad")
		want.Blend(icon('transform_states.dmi', "dirs4", d), ICON_ADD)
		if(!blend_dirs_same(A, d, want))
			CRASH("1 dir + 4 dirs: dir [d] is not grad with dirs4's dir [d] on it")
	// 4 dirs onto which 8 dirs are blended: the diagonals start as the south frame
	var/icon/B = icon('transform_states.dmi', "dirs4")
	B.Blend(icon('transform_states.dmi', "dirs8"), ICON_ADD)
	for(var/d in list(SOUTH, NORTH, EAST, WEST, SOUTHEAST, SOUTHWEST, NORTHEAST, NORTHWEST))
		var/icon/want = icon('transform_states.dmi', "dirs4", (d & (d - 1)) ? SOUTH : d)
		want.Blend(icon('transform_states.dmi', "dirs8", d), ICON_ADD)
		if(!blend_dirs_same(B, d, want))
			CRASH("4 dirs + 8 dirs: dir [d] is not the right frame")
