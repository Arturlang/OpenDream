// Catching an error in the middle of an expression has to clean up the stack

/proc/fail()
	throw "error"

/proc/RunTest()
	var/caught = 0
	var/list/out = list()
	for(var/i in 1 to 100)
		try
			out += list(i, "text", i + fail())
		catch
			caught++
	ASSERT(caught == 100)
	ASSERT(!length(out))
