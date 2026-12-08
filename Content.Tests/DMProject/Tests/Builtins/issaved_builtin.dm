// issaved() of built-in vars. Values from BYOND 516.1686.
/proc/RunTest()
	var/obj/O = new
	ASSERT(!issaved(O.appearance))
	ASSERT(!issaved(O.mouse_opacity))
	ASSERT(!issaved(O.animate_movement))
	ASSERT(!issaved(O.locs))
	ASSERT(!issaved(O.particles))
	ASSERT(!issaved(O.pixloc))
	ASSERT(issaved(O.icon))
	ASSERT(issaved(O.dir))
	var/mob/M = new
	ASSERT(!issaved(M.client))
	var/image/I = new
	ASSERT(!issaved(I.appearance))
	ASSERT(!issaved(I.loc))
	ASSERT(!issaved(I.x))
	ASSERT(issaved(I.icon_state))
	var/list/L = list()
	ASSERT(!issaved(L.len))
	ASSERT(!issaved(world.fps))
	ASSERT(!issaved(world.maxx))
	ASSERT(issaved(world.name))
	ASSERT(issaved(world.contents))
