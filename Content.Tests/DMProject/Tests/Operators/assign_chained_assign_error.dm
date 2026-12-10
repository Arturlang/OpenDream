// COMPILE ERROR OD0011
// BYOND 516: "bad assignment" ("invalid expression" when the result is used)
/proc/RunTest()
	var/z = 1
	(z += 1) = 3
