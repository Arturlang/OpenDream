/datum/kept
	var/dels = 0

/datum/kept/Del()
	dels++

/proc/RunTest()
	var/datum/kept/K = new
	var/list/L = list(K)
	del(K)
	ASSERT(isnull(K))
	K = L[1]
	ASSERT(K.dels == 1)

	del(L[1])
	ASSERT(L.len == 1)
	ASSERT(isnull(L[1]))
	ASSERT(K.dels == 2)
