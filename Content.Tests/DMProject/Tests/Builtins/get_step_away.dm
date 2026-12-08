// get_step_away(): Max, obstacles, a target that is not on the map. Values from BYOND 516.1686.
/world
	maxx = 20
	maxy = 20
	maxz = 1
	view = 5

/obj/gsa_wall
	density = 1

/proc/RunTest()
	var/obj/A = new(locate(10, 10, 1))
	var/turf/T = locate(9, 10, 1)

	// Max: a step only while the target is no farther than Max
	ASSERT(get_step_away(A, locate(13, 10, 1), 3) == T)
	ASSERT(isnull(get_step_away(A, locate(13, 10, 1), 2)))
	ASSERT(isnull(get_step_away(A, locate(13, 10, 1), 2.5)))
	// Left out, null, 0 or under 1: world.view + 1 (world.view is 5)
	ASSERT(get_step_away(A, locate(16, 10, 1)) == T)
	ASSERT(isnull(get_step_away(A, locate(17, 10, 1))))
	ASSERT(get_step_away(A, locate(16, 10, 1), null) == T)
	ASSERT(get_step_away(A, locate(16, 10, 1), 0) == T)
	ASSERT(get_step_away(A, locate(16, 10, 1), -1) == T)
	ASSERT(isnull(get_step_away(A, locate(17, 10, 1), 0.5)))
	// 32768 and more: no step
	ASSERT(get_step_away(A, locate(12, 10, 1), 32767) == locate(9, 10, 1))
	ASSERT(isnull(get_step_away(A, locate(12, 10, 1), 32768)))

	// Not an atom on the map: the target is straight south, Ref.y tiles away
	A.loc = locate(3, 3, 1)
	ASSERT(get_step_away(A, null) == locate(3, 4, 1))
	A.loc = locate(10, 10, 1)
	ASSERT(isnull(get_step_away(A, null)))
	ASSERT(get_step_away(A, null, 100) == locate(10, 11, 1))

	// A plain Ref goes over dense things; a dense one goes round them
	var/obj/gsa_wall/W1 = new(locate(11, 10, 1))
	var/obj/gsa_wall/W2 = new(locate(11, 9, 1))
	ASSERT(get_step_away(A, locate(7, 10, 1)) == locate(11, 10, 1))
	A.density = 1
	ASSERT(get_step_away(A, locate(7, 10, 1)) == locate(11, 11, 1))
	// Last of all, straight back towards the target
	for(var/d in list(NORTH, SOUTH, NORTHWEST, SOUTHWEST, NORTHEAST))
		new /obj/gsa_wall(get_step(A, d))
	ASSERT(get_step_away(A, locate(7, 10, 1)) == locate(9, 10, 1))
	new /obj/gsa_wall(locate(9, 10, 1))
	ASSERT(isnull(get_step_away(A, locate(7, 10, 1))))
	del W1
	del W2
