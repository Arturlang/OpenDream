// world.realtime was 0 to 9 (the milliseconds part of the time since 2000), so time2text(world.realtime) gave the day
// after midnight or 2000. BYOND: tenths of a second since 2000-01-01 00:00 GMT in a 32-bit float (steps of 1024 now),
// world.timeofday the same since midnight GMT, with a fraction.

/proc/regress_run()
	var/r = world.realtime
	var/t = world.timeofday
	regress_log("timeofday in range", t >= 0 && t < 864000)
	regress_log("realtime steps", r / 256 == round(r / 256))
	// realtime is midnight's plus timeofday, to the nearest step
	var/days = round((r - t) / 864000, 1)
	regress_log("days", days > 9800)
	regress_log("off", abs((r - days * 864000) - t) <= 1024)
	// Near midnight the step can round into the other day
	var/midnight = t < 2048 || t > 864000 - 2048
	regress_log("same date", midnight || time2text(r, "YYYY-MM-DD", 0) == time2text(t, "YYYY-MM-DD", 0))
	regress_log("zone", time2text(t, "hh", world.timezone) == time2text(t, "hh"))

	var/fractions = 0
	for(var/i in 1 to 20)
		sleep(1)
		if(world.timeofday != round(world.timeofday))
			fractions++
	regress_log("fraction", fractions > 5)

	for(var/i in list(6048000, 7000000, 8640000, 8000000000, 8514532352))
		regress_log("text of [num2text(i, 12)]", time2text(i, "YYYY-MM-DD hh:mm:ss", 0))
