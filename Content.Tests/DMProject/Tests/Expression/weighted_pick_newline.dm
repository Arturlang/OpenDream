// NSV13 starsystem.dm: a weight, then the value on the next line, and a trailing comma.
// BYOND 516: b is picked about 7 in 2000 times (weight 0.5 against 100).
/proc/RunTest()
	var/list/counts = list("a" = 0, "b" = 0, "c" = 0)
	for(var/i in 1 to 400)
		var/r = pick(
			"a", 0.5;
			"b",
			"c",
		)
		counts[r] += 1
	ASSERT(counts["a"] + counts["b"] + counts["c"] == 400)
	ASSERT(counts["a"] > 100 && counts["c"] > 100)
	ASSERT(counts["b"] < 30)
