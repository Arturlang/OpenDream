// A value half way between two steps rounds up (towards +inf). Values from BYOND 516.1686.
/proc/RunTest()
	ASSERT(round(1, 2) == 2)
	ASSERT(round(3, 2) == 4)
	ASSERT(round(5, 2) == 6)

	ASSERT(round(-1, 2) == 0)
	ASSERT(round(-3, 2) == -2)
