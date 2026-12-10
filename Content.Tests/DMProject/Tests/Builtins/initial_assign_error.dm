// COMPILE ERROR OD0011
// BYOND 516: "bad assignment"
/datum/bb
	var/speed = 2

/proc/RunTest()
	var/datum/bb/b = new
	initial(b.speed) = 7
