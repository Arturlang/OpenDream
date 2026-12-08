// BYOND 516.1686 accepts a parameter named args, and the parameter wins (OD warns: OD2213)
/proc/test(args)
	return args

/proc/RunTest()
	ASSERT(test(5) == 5)
