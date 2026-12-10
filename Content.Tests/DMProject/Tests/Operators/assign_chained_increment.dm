// BYOND 516: ++ and -- on an assignment in parens act on its left side only.
// The assignment itself does not run: its right side is not evaluated.
var/global/inc_calls = 0

/proc/inc_five()
	inc_calls++
	return 5

/proc/RunTest()
	var/z = 1
	var/r = (z += inc_five())++
	ASSERT(z == 2 && r == 1 && inc_calls == 0)
	z = 1
	r = (z += 5)--
	ASSERT(z == 0 && r == 1)
	z = 1
	r = ++(z += 5)
	ASSERT(z == 2 && r == 2)
	var/y = 0
	z = 7
	r = (y = z)++
	ASSERT(y == 1 && z == 7 && r == 0)
