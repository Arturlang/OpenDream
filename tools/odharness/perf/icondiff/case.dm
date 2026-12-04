// Guard for speed work on icon blending and icon generation (perf). Seeded Blend() of icons and colours (every
// blend mode, alpha, offsets, 1 dir onto 4 dirs and 4 onto 4, many states), then GetPixel() of a grid in each
// state and dir, and the same after image() made the icon a resource.

var/seed = 4242

/proc/rnd(n)
	seed = (seed * 75 + 74) % 65537
	return (seed % n) + 1

var/list/modes = list(ICON_ADD, ICON_SUBTRACT, ICON_MULTIPLY, ICON_OVERLAY, ICON_AND, ICON_OR, ICON_UNDERLAY)
var/list/states = list("solid", "grad", "alpha", "half", "checker", "asym", "dirs4")

/proc/dump(icon/I, tag)
	var/list/names = icon_states(I)
	for (var/s in names)
		for (var/d in list(SOUTH, NORTH, EAST, WEST))
			var/list/out = list()
			for (var/y = 1, y <= 32, y += 3)
				for (var/x = 1, x <= 32, x += 3)
					out += "[I.GetPixel(x, y, s, d)]"
			regress_log(tag, "[s] [d] [jointext(out, " ")]")

/proc/source()
	if (rnd(3) == 1)
		return rgb(rnd(256) - 1, rnd(256) - 1, rnd(256) - 1, rnd(256) - 1)
	var/icon/S
	if (rnd(3) == 1)
		// Many states: a blend reads the "" state, else the first. A blend before an Insert is not on the new frames.
		S = icon('test.dmi', "no such state")
		if (rnd(2) == 1)
			S.Blend(rgb(rnd(256) - 1, rnd(256) - 1, rnd(256) - 1, rnd(256) - 1), ICON_MULTIPLY)
		switch (rnd(3))
			if (1)
				S.Insert(icon('test.dmi', states[rnd(states.len)]), "")
			if (2)
				S.Insert(icon('test.dmi', states[rnd(states.len)]), "solid")
		S.Blend(rgb(rnd(256) - 1, rnd(256) - 1, rnd(256) - 1, rnd(256) - 1), ICON_OVERLAY)
		return S
	S = icon('test.dmi', states[rnd(states.len)])
	if (rnd(3) == 1)
		S.Blend(rgb(rnd(256) - 1, rnd(256) - 1, rnd(256) - 1, rnd(256) - 1), ICON_MULTIPLY)
	return S

/proc/regress_run()
	for (var/n in 1 to 60)
		var/icon/I
		if (rnd(4) == 1)
			// Many states, as TGMC's mob sheets
			I = icon('test.dmi', "dirs4")
			for (var/k in 1 to 3)
				I.Insert(icon('test.dmi', states[rnd(states.len)]), "k[k]")
		else
			I = icon('test.dmi', states[rnd(states.len)])
		var/list/done = list()
		for (var/b in 1 to rnd(4))
			var/from = source()
			var/mode = modes[rnd(modes.len)]
			var/ox = rnd(3) == 1 ? rnd(40) - 20 : 1
			var/oy = rnd(3) == 1 ? rnd(40) - 20 : 1
			I.Blend(from, mode, ox, oy)
			done += "[istext(from) ? from : "icon"] [mode] [ox],[oy]"
		regress_log("n[n]", jointext(done, "; "))
		dump(I, "n[n]")
		if (n % 5 == 0)
			var/image/M = image(I)
			dump(icon(M.icon), "n[n] image")
			// The same pixels made again are the same resource; other pixels are not
			var/icon/Same = icon(I)
			Same.Blend(rgb(255, 255, 255, 255), ICON_MULTIPLY)
			Same.Blend(rgb(255, 255, 255, 255), ICON_MULTIPLY)
			var/icon/Other = icon(I)
			Other.Blend(rgb(1, 0, 0), ICON_ADD)
			var/image/M2 = image(Same)
			var/image/M3 = image(Other)
			var/image/M4 = image(icon(I))
			regress_log("n[n] same", "[ref(M4.icon) == ref(M.icon)] [ref(M2.icon) == ref(M.icon)] [ref(M3.icon) == ref(M.icon)] [ref(M2.icon) == ref(M3.icon)] [ref(M.icon) == ref(I)]")
