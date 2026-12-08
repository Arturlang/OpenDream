// browse_rsc() of a value that is not a file gives "bad resource file"; a receiver that is not a mob or client is
// ignored (BYOND 516.1686). Goonstation's JSON assets send browse_rsc(null) when the asset could not be made.

/proc/brsc_err(target, value)
	try
		target << browse_rsc(value, "x.json")
	catch(var/exception/e)
		return e.name
	return "ok"

/proc/RunTest()
	var/mob/M = new
	var/datum/D = new
	ASSERT(brsc_err(M, null) == "bad resource file")
	ASSERT(brsc_err(world, null) == "bad resource file")
	ASSERT(brsc_err(M, "abc") == "bad resource file")
	ASSERT(brsc_err(M, 5) == "bad resource file")
	ASSERT(brsc_err(M, D) == "bad resource file")
	ASSERT(brsc_err(null, null) == "bad resource file")
	ASSERT(brsc_err(D, 'turf.dmi') == "ok")
	ASSERT(brsc_err(M, 'turf.dmi') == "ok")
	ASSERT(brsc_err(M, file("nope.json")) == "ok")
