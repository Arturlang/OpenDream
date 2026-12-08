// MISC-31: generator Rand() gives BYOND's values for the same rand_seed (BYOND 516.1686, headless). Generators
// take their numbers from rand(), one by one: NORMAL_RAND is 1/(1+e^-z), z the normal quantile of one number;
// LINEAR_RAND/SQUARE_RAND are sqrt/cbrt of lerp(low^2, high^2) / lerp(low^3, high^3); circle and sphere take the
// radius first, then a direction from 2*rand()-1 values (rejected values shift by one); square and cube take the
// half size, then a side (face) and a place on it. A box of 3 with LINEAR/SQUARE_RAND does y twice and z not at all.

/proc/same(a, b)
	if(istext(b))
		return a == b
	return abs(a - b) <= 0.0005 * max(1, abs(b))

/proc/check(generator/g, list/want_a, list/want_b)
	rand_seed(1)
	for(var/list/want in list(want_a, want_b))
		if(!want)
			break
		var/v = g.Rand()
		if(length(want) == 1)
			if(!same(v, want[1]))
				CRASH("[g]: [v], BYOND [want[1]]")
			continue
		for(var/i in 1 to length(want))
			if(!same(v[i], want[i]))
				CRASH("[g]: [json_encode(list(v[1], v[2]))] (axis [i] [v[i]]), BYOND [json_encode(want)]")

/proc/RunTest()
	check(generator("num", 0, 1, NORMAL_RAND), list(0.44781), list(0.940717))
	check(generator("num", 2, 10, LINEAR_RAND), list(6.63582), list(9.98648))
	check(generator("num", 10, 2, LINEAR_RAND), list(5.36418), list(2.01352))
	check(generator("num", 2, 10, SQUARE_RAND), list(7.49888), list(9.99068))
	check(generator("vector", list(2, 4), list(10, 20), LINEAR_RAND), list(6.63582,13.2716), list(9.98648,19.973))
	check(generator("box", list(2, 4), list(10, 20), SQUARE_RAND), list(7.49888,19.9814), list(8.97343,19.5436))
	check(generator("box", list(2, 4, 1), list(10, 20, 5), LINEAR_RAND), list(6.63582,19.9838,3.8813), list(9.67086,4.01642,1.5125))
	check(generator("circle", 5, 10, UNIFORM_RAND), list(3.21571,6.31332), list(-4.41555,-2.34705))
	check(generator("circle", 0, 1, LINEAR_RAND), list(0.293096,0.575428), list(-0.00944125,-0.00501842))
	check(generator("sphere", 2, 10, NORMAL_RAND), list(-2.96721,-4.58342,-1.16276), list(-1.89846,-2.61575,2.875))
	check(generator("square", 4, 10, UNIFORM_RAND), list(-6.50213,-6.35569), list(-8.32195,-3.83191))
	check(generator("square", 2, 10, LINEAR_RAND), list(-6.63582,-6.48637), list(-8.55284,-3.93823))
	check(generator("cube", 4, 10, UNIFORM_RAND), list(-6.50213,-2.86516,-6.28247), list(-9.58218,-7.13655,9.59534))
	check(generator("color", "#102030", "#f0e0d0", NORMAL_RAND), list("#747577"), list("#e2d4c6"))
	check(generator("num", -10, -2, LINEAR_RAND), list(-7.74376), list(-2.06645))
	check(generator("num", 12, 2, LINEAR_RAND), list(6.1017), list(2.0164))
	check(generator("sphere", 15, 0, SQUARE_RAND), list(-2.01622,-3.11444,-0.7901), null)
	// TGMC howitzer: equal sizes, both sides of 0: even
	check(generator("vector", list(10, -20), list(-10, -20), SQUARE_RAND), list(1.65956,-20), list(-9.9437,-20))
	// Vector bounds make a square of size 0 on BYOND
	check(generator("square", list(2, 4), list(10, 20), UNIFORM_RAND), list(0, 0), list(0, 0))
