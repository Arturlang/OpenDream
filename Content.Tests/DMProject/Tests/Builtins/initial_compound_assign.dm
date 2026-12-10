// NSV13 gun.dm: "x = initial(y) *= 0.75". BYOND 516 compiles initial(v) op= and initial(v)++
// as the op on v itself (not on its initial value). Plain "initial(v) = x" is an error there.
/datum/bb
	var/speed = 2

/proc/RunTest()
	var/datum/bb/b = new
	b.speed = 5
	var/r = initial(b.speed) *= 2
	ASSERT(r == 10)
	ASSERT(b.speed == 10)
	initial(b.speed)++
	ASSERT(b.speed == 11)
	initial(b.speed) -= 3
	ASSERT(b.speed == 8)
	ASSERT(initial(b.speed) == 2)
	var/v = 3
	var/r2 = initial(v) += 1
	ASSERT(r2 == 4 && v == 4)
