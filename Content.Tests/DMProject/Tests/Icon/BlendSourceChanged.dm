// A blend source that is used again after a change must give its new pixels; a blend made before keeps the old.
// OD blends an icon with no operations straight from its frames (no copy): the change must end that.
// Digests 1, 2, 5, 6 and 7 are from BYOND 516.1686. Digests 3 and 4 are OD's, the same before and after the
// change (2026-12-07): BYOND gives 04a555d3fa4106a23647253debd96dab for both (a 4 dir icon blended onto a 1 dir
// icon). That gap is older and open.

/proc/blend_source_digest(icon/I)
	var/list/out = list("[I.Width()]x[I.Height()]")
	for(var/state in icon_states(I))
		out += "<[state]>"
		for(var/dir in list(SOUTH, NORTH, EAST, WEST))
			for(var/y = 1; y <= I.Height(); y += 2)
				for(var/x = 1; x <= I.Width(); x += 2)
					out += "[I.GetPixel(x, y, state, dir)]"
	return md5(jointext(out, ","))

/proc/RunTest()
	var/list/results = list()
	// A plain state of a file as the mask, then the mask changes
	var/icon/M = icon('transform_states.dmi', "half")
	var/icon/A = icon('transform_states.dmi', "grad")
	A.Blend(M, ICON_MULTIPLY)
	M.Blend(rgb(0, 90, 200), ICON_ADD)
	var/icon/B = icon('transform_states.dmi', "grad")
	B.Blend(M, ICON_MULTIPLY)
	results += blend_source_digest(A)
	results += blend_source_digest(B)
	// A source of 4 dirs; then a state is inserted and the source is turned
	var/icon/D = icon('transform_states.dmi', "dirs4")
	var/icon/E = icon('transform_states.dmi', "solid")
	E.Blend(D, ICON_OVERLAY, 3, 2)
	D.Insert(icon('transform_states.dmi', "grad"), "dirs4", SOUTH)
	var/icon/F = icon('transform_states.dmi', "solid")
	F.Blend(D, ICON_OVERLAY, 3, 2)
	D.Turn(90)
	var/icon/G = icon('transform_states.dmi', "solid")
	G.Blend(D, ICON_OVERLAY)
	results += blend_source_digest(E)
	results += blend_source_digest(F)
	results += blend_source_digest(G)
	// A scaled source (its frames are a transform's atlas), then flipped
	var/icon/S = icon('transform_states.dmi', "grad")
	S.Scale(16, 16)
	var/icon/H = icon('transform_states.dmi', "solid")
	H.Blend(S, ICON_OVERLAY, 5, 5)
	S.Flip(EAST)
	var/icon/J = icon('transform_states.dmi', "solid")
	J.Blend(S, ICON_OVERLAY, 5, 5)
	results += blend_source_digest(H)
	results += blend_source_digest(J)
	var/got = jointext(results, " ")
	var/expected = "ff1f7fadf860cf3a6b9e5b2f2d096c1b ffa479f0a2e8ddb4b644ef3dd2099157 fdfbce274943708f986d7fb552e22671 fdfbce274943708f986d7fb552e22671 8906c8cde00673b8765ae4c15afbf72a 1278ad7871fd024f852bb7741335429c f89d6e9c8393614a34c0f5d7e8f76571"
	if(got != expected)
		CRASH("got [got]")
