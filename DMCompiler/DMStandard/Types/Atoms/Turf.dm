/turf
	parent_type = /atom

	layer = TURF_LAYER

	// Cross() of the turf, then of its contents from the top. Move() bumps the atom that refuses.
	Enter(atom/movable/O, atom/oldloc)
		if (!src.Cross(O))
			__od_set_blocker(O, src)
			return FALSE

		var/list/crossed = src.contents
		for (var/i = crossed.len; i >= 1; i--)
			var/atom/movable/content = crossed[i]
			if (content != O && !content.Cross(O))
				__od_set_blocker(O, content)
				return FALSE

		return TRUE

	// Uncross() of the turf, then of its contents
	Exit(atom/movable/O, atom/newloc)
		if (!src.Uncross(O))
			return FALSE

		for (var/atom/movable/content in src)
			if (content != O && !content.Uncross(O))
				return FALSE

		return TRUE

	Entered(atom/movable/Obj, atom/OldLoc)
		..()
		Crossed(Obj)
		// /atom/movable/Move() is responsible for calling Crossed() on contents

	Exited(atom/movable/Obj, atom/newloc)
		..()
		Uncrossed(Obj)
		// /atom/movable/Move() is responsible for calling Uncrossed() on contents
