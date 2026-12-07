// MISC-30: a runtime error is reported on its own line. OD gave the line before when the line starts with a fused
// instruction (TGMC human_damage.dm:16 was reported as :15), and a caught error had the line of the catch.
/datum/line_thing
	var/datum/line_thing/species

/datum/line_thing/proc/f()
	return 1

/proc/RunTest()
	var/datum/line_thing/t = new
	var/where = 0
	var/want = 0
	try
		var/a = t.f()
		want = __LINE__ + 1
		var/b = ((t.species.species) ? 0 : t.f())
		where = a + b
	catch(var/exception/e)
		where = e.line
	ASSERT(where == want)
