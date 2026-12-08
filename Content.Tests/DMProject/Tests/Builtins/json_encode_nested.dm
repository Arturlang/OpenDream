// json_encode() called again while one runs (from an operator"" of an item) gives both results whole.
// OD keeps one text builder for json_encode(); a call inside a call must not share it.

/datum/json_nested/proc/operator""()
	return "D[json_encode(list("in" = list(1, 2)))]"

/proc/RunTest()
	var/datum/json_nested/D = new
	var/got = json_encode(list("a" = D, "b" = list(3, "x"), "c" = "[D]"))
	// md5 of BYOND 516.1686's text: {"a":"D{\"in\":[1,2]}","b":[3,"x"],"c":"D{\"in\":[1,2]}"}
	var/expected = "bd72162f9ac83abcee91c010c654a42d"
	if(md5(got) != expected)
		CRASH("got [got] md5 [md5(got)]")
	// Many calls in a row give the same text each time
	for(var/i in 1 to 3)
		if(json_encode(list("a" = D, "b" = list(3, "x"), "c" = "[D]")) != got)
			CRASH("call [i] differs")
