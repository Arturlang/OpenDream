// A named space, then the index with no name: the index is the last argument (BYOND 516, parity global gradient).
// /tg/ BlendHSV: gradient(0, a, 1, b, "loop", space = COLORSPACE_HSV, amount)
/proc/RunTest()
	ASSERT(gradient(0, "red", 1, "blue", "loop", space = COLORSPACE_HSV, 0.25) == "#ff0080")
	ASSERT(gradient(0, "#000000", 1, "#ff8000", "loop", space = COLORSPACE_HSV, 0.5) == "#804000")
	ASSERT(gradient("red", "blue", space = COLORSPACE_RGB, 0.25) == "#bf003f")
	ASSERT(gradient("red", space = 0, "blue", 0.25) == "#bf003f")
	ASSERT(gradient(space = 0, "red", "blue", 0.25) == "#bf003f")
	ASSERT(gradient(list("red", "blue"), 0.25, space = COLORSPACE_HSV) == "#bf003f")
	// Grey takes the hue of the other colour; in HSV black also takes its saturation
	ASSERT(gradient("#808080", "#0000ff", space = COLORSPACE_HSV, index = 0.5) == "#6060c0")
	ASSERT(gradient("#0000ff", "#000000", space = COLORSPACE_HSV, index = 0.5) == "#000080")
	ASSERT(gradient("#000000", "#ff8000", space = COLORSPACE_HSL, index = 0.5) == "#604020")

	// The last argument has a name, or it is no number: no index
	var/error
	try
		gradient("red", "blue", 0.25, space = 0)
	catch(var/exception/e)
		error = e.name
	ASSERT(findtext(error, "missing index"))
	error = null
	try
		gradient(list("red", "blue"), space = 0, 0.25)
	catch(var/exception/e2)
		error = e2.name
	ASSERT(findtext(error, "missing index"))
