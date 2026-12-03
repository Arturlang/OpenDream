// animate() keeps the last object for animate() without an object, but holds no reference to it.
// TGMC create_and_destroy: the last object each proc animated was never collected (hard deletes).
/obj/animate_keep_test

/proc/RunTest()
	var/obj/animate_keep_test/O = new
	var/O_ref = ref(O)
	animate(O, alpha = 0, time = 10)
	animate(pixel_x = 4, time = 10)
	O = null
	ASSERT(isnull(locate(O_ref)))

	// A chained step after the object is gone does nothing
	ASSERT(isnull(animate(pixel_y = 4, time = 10)))

	var/obj/animate_keep_test/S = new
	var/S_ref = ref(S)
	_animate_keep_spawned(S)
	S = null
	ASSERT(isnull(locate(S_ref)))

/proc/_animate_keep_spawned(obj/target)
	spawn(-1)
		animate(target, alpha = 0, time = 10)
