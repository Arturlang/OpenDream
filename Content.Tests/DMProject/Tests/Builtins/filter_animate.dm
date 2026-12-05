// animate() of a filter sets its vars at once, chained steps too (BYOND 516, parity vars filterargs.anim).
// /tg/ healthdoll: animate(F, alpha = 200, time = 15, loop = -1); animate(alpha = 0, time = 15)
/proc/RunTest()
	var/obj/O = new
	O.filters += filter(type = "outline", size = 1, alpha = 0)
	animate(O.filters[1], alpha = 200, time = 10, loop = -1)
	ASSERT(O.filters[1]:alpha == 200)
	animate(alpha = 50, time = 10)
	ASSERT(O.filters[1]:alpha == 50)

	O.filters += filter(type = "drop_shadow", x = 1, name = "s")
	animate(O.filters["s"], x = 5, y = 2, time = 10, flags = ANIMATION_RELATIVE)
	ASSERT(O.filters["s"]:x == 6)
	ASSERT(O.filters["s"]:y == 1)
	ASSERT(length(O.filters) == 2)

	var/error
	try
		animate(O.filters[1], bogus = 3, time = 5)
	catch(var/exception/e)
		error = e.name
	ASSERT(findtext(error, "bad arg name 'bogus'"))

	error = null
	var/F = filter(type = "blur", size = 1)
	try
		animate(F, size = 4, time = 10)
	catch(var/exception/e2)
		error = e2.name
	ASSERT(findtext(error, "Cannot animate abstract filter"))
	ASSERT("[F]" == "")
