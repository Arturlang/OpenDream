// TGMC and tgstation override /atom/Enter() and /atom/Exit() and do not call ..(), so that Cross() and
// Uncross() of the contents do not run. Broke on OD when DMStandard put the turf rules in /turf/Exit():
// that override is below /atom/Exit(), so the game override did not replace it, and every move off a
// turf with contents failed (no WASD, no throw).
var/atom_enter_calls = 0
var/atom_exit_calls = 0
var/cross_calls = 0
var/uncross_calls = 0

/atom/Enter(atom/movable/arriving, atom/oldloc)
	atom_enter_calls++
	return TRUE

/atom/Exit(atom/movable/leaving, atom/newloc)
	atom_exit_calls++
	return TRUE

/atom/Cross(atom/movable/O)
	cross_calls++
	return FALSE

/atom/Uncross(atom/movable/O)
	uncross_calls++
	return FALSE

/obj/thing
	density = 1

/mob/walker
	density = 1

// A turf override that calls ..() must reach the game /atom/Exit()
/turf/special/Exit(atom/movable/leaving, atom/newloc)
	return ..()

/proc/regress_counts(step)
	regress_log("[step] Enter calls", atom_enter_calls)
	regress_log("[step] Exit calls", atom_exit_calls)
	regress_log("[step] Cross calls", cross_calls)
	regress_log("[step] Uncross calls", uncross_calls)
	atom_enter_calls = 0
	atom_exit_calls = 0
	cross_calls = 0
	uncross_calls = 0

/proc/regress_run()
	var/turf/A = locate(2, 2, 1)
	var/turf/B = locate(3, 2, 1)
	var/mob/walker/M = new(A)
	new /obj/thing(A)
	new /obj/thing(B)

	var/r = M.Move(B, EAST)
	regress_log("Move to dense neighbour", r)
	regress_log("Move to dense neighbour loc", M.loc == B)
	regress_counts("Move")

	r = step(M, WEST)
	regress_log("step back", r)
	regress_log("step back loc", M.loc == A)
	regress_counts("step")

	var/turf/special/S = new(locate(4, 4, 1))
	M.loc = S
	new /obj/thing(S)
	r = step(M, EAST)
	regress_log("step off /turf/special", r)
	regress_log("step off /turf/special loc", M.loc == locate(5, 4, 1))
	regress_counts("special")
