// Values from BYOND 516.1686. client inactivity, bounds and bound_* are read-only there ("cannot change
// constant value"), so they are not set below.
/proc/RunTest()
	world.maxx = 2
	world.maxy = 2
	world.maxz = 1
	var/sound/S = sound()
	var/obj/O = new()
	var/matrix/M = matrix()

	S.atom = O
	S.transform = M
	ASSERT(S.atom == O)
	ASSERT(S.transform == M)

	O.icon_w = 2
	O.icon_z = 3
	ASSERT(O.icon_w == 2)
	ASSERT(O.icon_z == 3)
	ASSERT(isnull(O.pixloc))

	// Setting pixloc moves the object there
	O.pixloc = pixloc(1, 1, 1)
	ASSERT(O.loc == locate(1, 1, 1))

/client/proc/TestImplementationVars()
	lazy_eye = lazy_eye
	edge_limit = edge_limit
	pixel_x = pixel_x
	pixel_y = pixel_y
	pixel_z = pixel_z
	pixel_w = pixel_w
	tick_lag = tick_lag
	script = script
	color = color
	control_freak = control_freak
	fps = fps
	dir = dir
	glide_size = glide_size
	virtual_eye = virtual_eye
