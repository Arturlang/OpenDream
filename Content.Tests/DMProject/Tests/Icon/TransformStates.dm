// Scale(), Crop() and Shift() on icons of many states, dirs and frames, then blends and reads.
// OD makes the new frames of a state when they are first read: the result must be as if made at once.
// Digests 1, 5 and 6 are from BYOND 516.1686. Digests 2, 3, 4 and 7 are OD's from before the lazy states
// (2026-12-07, main b84d521e): BYOND gives 1d218bf04e3c0bb75a39cf9e6061c9e5 (2 and 3),
// 157e56110215060fe09323cf7bd80e7b (4) and 6ad41f6f6925c3259fcd8a9c82e53331 (7). That gap is older and open.

/proc/transform_states_digest(icon/I)
	var/list/out = list("[I.Width()]x[I.Height()]")
	for(var/state in icon_states(I))
		out += "<[state]>"
		for(var/dir in list(SOUTH, NORTH, EAST, WEST, SOUTHEAST, NORTHWEST))
			for(var/frame in 1 to 3)
				for(var/y = 1; y <= I.Height(); y += 3)
					for(var/x = 1; x <= I.Width(); x += 3)
						out += "[I.GetPixel(x, y, state, dir, frame)]"
	return md5(jointext(out, ","))

/proc/RunTest()
	var/list/results = list()
	// All the file's states: a state that is not in the file
	var/icon/A = icon(icon('transform_states.dmi', "none"))
	A.Blend(icon('transform_states.dmi', "half"), ICON_MULTIPLY)
	A.Scale(12, 20)
	results += transform_states_digest(A)
	// An operation after the transform, then a second transform
	A.Blend(rgb(40, 0, 90), ICON_ADD)
	A.Scale(40, 8)
	results += transform_states_digest(A)
	// A copy made before the source is changed again keeps the old pixels
	var/icon/B = icon(A)
	A.Crop(3, 2, 30, 7)
	results += transform_states_digest(B)
	results += transform_states_digest(A)
	// Shift and a blend of the transformed icon into another, read only through the other
	var/icon/C = icon('transform_states.dmi')
	C.Shift(NORTHEAST, 5)
	var/icon/D = icon('transform_states.dmi', "solid")
	var/icon/E = icon(C)
	E.Scale(16, 16)
	D.Blend(E, ICON_OVERLAY, 4, 9)
	results += transform_states_digest(D)
	results += transform_states_digest(C)
	// Insert of a transformed icon's state into another icon
	var/icon/F = icon('transform_states.dmi', "grad")
	var/icon/G = icon('transform_states.dmi', "dirs4")
	G.Scale(32, 16)
	F.Insert(G, "inserted")
	results += transform_states_digest(F)
	var/expected = "c1f10106d50699ce78c5b68598a76dbc 508b223b848162996480fb30262de372 508b223b848162996480fb30262de372 520c769babbfcb872bff7eac84ff3c81 c481b6656d64ed17a6cc15611cc86670 aa92549683ef223a47ba45319c92e489 bc805441c17442089b8d438818d7346b"
	var/got = jointext(results, " ")
	if(got != expected)
		CRASH("got [got]")
