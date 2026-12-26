// NOBYOND
/proc/RunTest()
	var/datum/thing = new()
	var/datum/other = thing
	del(thing)

	ASSERT(isnull(other.type))
