// alpha of an outline or drop_shadow filter is the alpha byte of its color (BYOND 516, parity vars filterargs).
// /tg/ healthdoll: filter(type = "outline", color = "#FF0033", alpha = 0, size = 1.2)
/proc/RunTest()
	var/obj/O = new
	O.filters += filter(type = "outline", color = "#FF0033", alpha = 0, size = 1.2)
	ASSERT(length(O.filters) == 1)
	var/F = O.filters[1]
	ASSERT(F:alpha == 0)
	ASSERT(F:color == "#ff003300")

	F = filter(type = "outline")
	ASSERT(F:alpha == 255)
	F:alpha = 64
	ASSERT(F:color == "#00000040")
	F = filter(type = "outline", alpha = 300)
	ASSERT(F:alpha == 255)

	F = filter(type = "drop_shadow")
	ASSERT(F:alpha == 128)
	F = filter(type = "drop_shadow", color = "#ff000080", alpha = 0)
	ASSERT(F:color == "#ff000000")

	F = filter(type = "color", alpha = 0.5)
	ASSERT(F:alpha == 0.5)
	F = filter(type = "layer")
	ASSERT(F:alpha == 1)

	// Types with no alpha still give the error, as BYOND
	var/error
	try
		F = filter(type = "blur", alpha = 0)
	catch(var/exception/e)
		error = e.name
	ASSERT(findtext(error, "filter argument alpha not found"))
