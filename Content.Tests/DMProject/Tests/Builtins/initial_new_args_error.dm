// COMPILE ERROR OD0100
// BYOND 516: "new: bad variable"
/obj/inew2
	var/T = /obj/inew2

/proc/RunTest()
	var/obj/inew2/o = new
	var/a = initial(new o.T(null))
