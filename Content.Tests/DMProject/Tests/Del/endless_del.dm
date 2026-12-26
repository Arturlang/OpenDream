// RUNTIME ERROR, NOBYOND
// BYOND ends every proc in the chain. We only check that the server keeps running.
/datum/endless
	var/dels = 0

/datum/endless/Del()
	dels++
	del(src)

/proc/RunTest()
	var/datum/endless/E = new
	var/list/L = list(E)
	del(E)
	E = L[1]
	ASSERT(E.dels > 100)
