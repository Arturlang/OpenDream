// Unary minus on a pointer dereference: -*p (BYOND 516.1686; Ratwood pestra.dm: adjustToxLoss(-*situational_bonus))
/proc/neg(p)
	return -*p

/proc/RunTest()
	var/n = 4
	ASSERT(neg(&n) == -4)
	var/m = !*(&n)
	ASSERT(m == 0)
	var/k = ~*(&n)
	ASSERT(k == ~4)
	// Other unary operators after a sign (BYOND 516.1686)
	var/x = 3
	var/y = -x++
	ASSERT(y == -3)
	ASSERT(x == 4)
	ASSERT(-!0 == -1)
	ASSERT(-~0 == -16777215)
	ASSERT(- -x == 4)
	ASSERT(-++x == -5)
	ASSERT(-2 ** 2 == 4)
