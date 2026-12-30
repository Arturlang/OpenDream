/atom/movable
	var/screen_loc
	var/vis_flags = 0

	var/tmp/animate_movement = FORWARD_STEPS
	var/tmp/list/locs = null
	var/glide_size = 0
	var/step_size = 32
	var/tmp/bound_x
	var/tmp/bound_y
	var/tmp/bound_width
	var/tmp/bound_height

	//Undocumented var. "[x],[y]" or "[x],[y] to [x2],[y2]" based on bound_* vars
	var/bounds

	var/tmp/particles/particles

	// OpenDream only (/datum/od_grid): what a moving hull does with this. 0: the normal rule (bumped ahead, or run over
	// when anchored; a dense anchored obj stops the hull). 1: passes through it (not bumped, not run over, no
	// near_hull()): ghosts, camera eyes, incorporeal things. 2: it stops the hull as a wall does, and is not moved.
	// Things on the ship's own turfs still go with it.
	var/od_hull_pass = 0

	proc/Bump(atom/Obstacle)

	// OpenDream only (PHYS-2): a drift (od_drift) changes loc to the tile its centre is in by this. False: it stops.
	proc/od_drift_step(turf/T, Dir)
		return Move(T, Dir)

	// OpenDream only (PHYS-2): may a drift's front edge go into T (next to loc)? True: blocked (it stops against T).
	// Default: T.Enter(); when that refuses, a Move(T, Dir) gives the Bump() a step would.
	proc/od_drift_blocked(turf/T, Dir)
		if (T.Enter(src, loc))
			return FALSE
		Move(T, Dir)
		return TRUE

	// OpenDream only: would T block it (asked for the tiles up to two ticks ahead of a drift, before contact)? It
	// must not act (no Bump); od_drift_blocked() is asked again at contact. Default: T.Enter() (BYOND's acts not).
	proc/od_drift_ahead(turf/T, Dir)
		return !T.Enter(src, loc)

	// OpenDream only (PHYS-2): the drift ended (a stop against a block, od_drift_stop, moved off the map or into a
	// container). Called after it; it may start a new drift.
	proc/od_drift_ended()

	// Returns 32 for a slide to a turf next to this one, and 1 for other moves
	proc/Move(atom/NewLoc, Dir=0) as num
		// The direction is set before the move, also when the move fails. Without Dir, it is from x and y alone.
		// A Dir that is not a number is 0.
		if (!isnum(Dir))
			Dir = 0
		if (Dir)
			dir = Dir & 255
		if (isnull(NewLoc))
			return FALSE
		if (loc == NewLoc)
			// BYOND puts the mover at the end of its group in contents again
			loc = NewLoc
			return TRUE
		if (!Dir && isturf(loc) && isturf(NewLoc))
			var/new_dir = 0
			if (NewLoc.x > loc.x)
				new_dir |= EAST
			else if (NewLoc.x < loc.x)
				new_dir |= WEST
			if (NewLoc.y > loc.y)
				new_dir |= NORTH
			else if (NewLoc.y < loc.y)
				new_dir |= SOUTH
			if (new_dir)
				dir = new_dir

		var/area/oldarea = isarea(loc?.loc) ? loc.loc : null
		var/area/newarea = isarea(NewLoc.loc) ? NewLoc.loc : null
		var/consider_area = (oldarea != newarea)

		if (!isnull(loc))
			// Loc first
			if (!loc.Exit(src, NewLoc))
				return FALSE
			// Area second
			if (consider_area && !isnull(oldarea) && !oldarea.Exit(src, NewLoc))
				return FALSE

		__od_set_blocker(src, null)
		var/loc_entered = NewLoc.Enter(src, loc)
		if (loc_entered && isturf(NewLoc))
			// Movables from other turfs whose bounds cover NewLoc
			var/oldturf = isturf(loc) ? loc : null
			for (var/atom/movable/cover in NewLoc)
				if (cover.loc != NewLoc && cover != src && !(oldturf && (cover in oldturf)) && !cover.Cross(src))
					__od_set_blocker(src, cover)
					loc_entered = FALSE
					break
		var/area_entered = !consider_area || isnull(newarea) || newarea.Enter(src, loc)
		if (!loc_entered || !area_entered)
			// Bump the atom that refused, or the turf when an Enter() override refused
			var/atom/blocker = __od_take_blocker(src)
			if (!area_entered)
				src.Bump(newarea)
			else if (blocker)
				src.Bump(blocker)
			else if (isturf(NewLoc))
				src.Bump(NewLoc)

			return FALSE
		else
			var/atom/oldloc = loc
			loc = NewLoc

			// First, call Exited() on the old turf and Uncrossed() on its contents
			oldloc?.Exited(src, NewLoc)
			// A wide movable that covers both turfs is neither left nor entered
			var/newturf = isturf(loc) ? loc : null
			var/oldturf = isturf(oldloc) ? oldloc : null
			for (var/atom/movable/uncrossed in oldloc)
				if (!(newturf && (uncrossed in newturf)))
					uncrossed.Uncrossed(src)
			
			// Second, call Exited() on the old area
			if (consider_area)
				oldarea?.Exited(src, loc)

			// Third, call Entered() on the new turf and Crossed() on its contents
			loc.Entered(src, oldloc)
			for (var/atom/movable/crossed in loc)
				if(crossed != src && !(oldturf && (crossed in oldturf)))
					crossed.Crossed(src)

			// Fourth, call Entered() on the new area
			if (consider_area)
				newarea?.Entered(src, oldloc)

			if (isturf(oldloc) && isturf(loc) && oldloc.z == loc.z && max(abs(oldloc.x - loc.x), abs(oldloc.y - loc.y)) == 1)
				return 32
			return TRUE
