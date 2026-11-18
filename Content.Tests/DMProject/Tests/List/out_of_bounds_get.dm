// BYOND: reading or writing outside a list is a runtime, and the list does not grow
/proc/RunTest()
	var/list/L = list("first")
	var/list/indices = list(0, 2, -1)
	for(var/i in indices)
		var/passed = TRUE
		try
			var/v = L[i]
			passed = FALSE
		catch
		ASSERT(passed)

	for(var/i in list(0, 3))
		var/passed = TRUE
		try
			L[i] = "x"
			passed = FALSE
		catch
		ASSERT(passed)
	ASSERT(L.len == 1)
	ASSERT(L[1] == "first")

	var/list/empty = list()
	var/passed = TRUE
	try
		var/v = empty[1]
		passed = FALSE
	catch
	ASSERT(passed)
