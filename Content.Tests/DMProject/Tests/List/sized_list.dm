/proc/RunTest()
	var/list/L = new(1)
	ASSERT(L.len == 1)
	ASSERT(isnull(L[1]))

	L[1] = "first"
	ASSERT(L.len == 1)
	ASSERT(L[1] == "first")

	// BYOND: a write past the end is a runtime, not growth
	var/passed = TRUE
	try
		L[3] = "third"
		passed = FALSE
	catch
	ASSERT(passed)
	ASSERT(L.len == 1)
