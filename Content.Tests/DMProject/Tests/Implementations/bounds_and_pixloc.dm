// Values from BYOND 516.1686 (passes there). bounds() of an object on no map is a runtime error.
/proc/RunTest()
	world.maxx = 3
	world.maxy = 3
	world.maxz = 1
	var/obj/object = new()

	var/error = 0
	try
		bounds(object, 0)
	catch
		error = 1
	ASSERT(error)
	ASSERT(isnull(bound_pixloc(object, EAST)))

	object.loc = locate(2, 2, 1)
	var/list/inside = bounds(object, 0)
	ASSERT(object in inside)
	ASSERT(inside[1] == object.loc)

	var/list/outside = obounds(object, 0)
	ASSERT(!(object in outside))

	object.step_x = 2
	object.step_y = 3
	object.bound_x = 1
	object.bound_y = 2
	object.bound_width = 32
	object.bound_height = 32

	var/pixloc/edge = bound_pixloc(object, EAST)
	ASSERT(edge.x == 68)
	ASSERT(edge.y == 54)

	var/pixloc/location = pixloc(1, 1, 1)
	ASSERT(location.x == 1)
	ASSERT(location.y == 1)
	ASSERT(location.z == 1)
	ASSERT(location.step_x == 0)
	ASSERT(location.step_y == 0)

	del(object)
