// T38 (TGMC multitile tanks): /obj/hitbox is a dense object with bound_x = -32, bound_y = -32 and 96x96 bounds
// (3x3 tiles around its loc), moved with the tank by forceMove(). /obj/hitbox/medium has bound_x 0, bound_y -32,
// 64x64. Its locs, bounds(), obounds(), turf contents, which steps it blocks and the Cross/Bump/Entered events.

/turf
	var/tag2

/turf/Entered(atom/movable/A, atom/oldloc)
	if(istype(A, /obj/hb))
		regress_log("turf_entered", "[x],[y] [A.name]")
	..()

/turf/Exited(atom/movable/A, atom/newloc)
	if(istype(A, /obj/hb))
		regress_log("turf_exited", "[x],[y] [A.name]")
	..()

/obj/hb
	name = "hb"
	density = 1
	anchored = 1
	bound_x = -32
	bound_y = -32
	bound_width = 96
	bound_height = 96

/obj/hb/medium
	name = "hbm"
	bound_x = 0
	bound_y = -32
	bound_width = 64
	bound_height = 64

/obj/hb/Crossed(atom/movable/A)
	regress_log("crossed", "[name] by [A.name] at [A.x],[A.y]")

/obj/hb/Uncrossed(atom/movable/A)
	regress_log("uncrossed", "[name] by [A.name] at [A.x],[A.y]")

/mob/walker
	name = "walker"

/mob/walker/Bump(atom/A)
	regress_log("bump", "[name] bumped [A.name] at [x],[y]")

/proc/turfs_text(list/L)
	var/list/out = list()
	for(var/turf/T in L)
		out += "[T.x],[T.y]"
	for(var/atom/movable/A in L)
		out += "[A.name]@[A.x],[A.y]"
	return out.Join(" ")

/proc/hb_state(obj/hb/H, tag)
	regress_log("[tag] loc", "[H.loc ? "[H.x],[H.y]" : "null"] step [H.step_x],[H.step_y]")
	regress_log("[tag] locs", turfs_text(H.locs))
	regress_log("[tag] bounds", turfs_text(bounds(H)))
	regress_log("[tag] obounds", turfs_text(obounds(H)))
	var/list/holding = list()
	for(var/turf/T in block(locate(1, 1, 1), locate(10, 10, 1)))
		if(H in T.contents)
			holding += "[T.x],[T.y]"
		if(locate(H.type) in T)
			if(!(H in T.contents))
				holding += "locate-only [T.x],[T.y]"
	regress_log("[tag] in contents of", holding.Join(" "))

/proc/walk_into(obj/hb/H, tag)
	// A walker one tile out from each side of the 3x3 around 5,5, stepping in
	var/mob/walker/W = new
	for(var/list/s in list(list(5, 8, SOUTH), list(5, 2, NORTH), list(8, 5, WEST), list(2, 5, EAST), list(7, 8, SOUTH), list(8, 7, WEST)))
		W.loc = locate(s[1], s[2], 1)
		var/r = step(W, s[3])
		regress_log("[tag] step from [s[1]],[s[2]] dir [s[3]]", "[r] now [W.x],[W.y]")
	// Standing inside (put there), then stepping out and in
	W.loc = locate(5, 5, 1)
	regress_log("[tag] inside step east", "[step(W, EAST)] now [W.x],[W.y]")
	regress_log("[tag] inside step east again", "[step(W, EAST)] now [W.x],[W.y]")
	del W

/proc/regress_run()
	var/obj/hb/H = new(null)
	H.forceMove(locate(5, 5, 1))
	hb_state(H, "at 5,5")
	walk_into(H, "at 5,5")
	H.forceMove(locate(6, 5, 1))
	hb_state(H, "forceMove 6,5")
	// Not checked: Move() of it. BYOND moves it by pixels and keeps the loc at the box's corner tile (loc 5,5
	// step 32,32); TGMC never calls Move() on a hitbox (move_resist INFINITY, forceMove only).
	H.loc = locate(5, 5, 1)
	hb_state(H, "loc 5,5")
	// The tank turns: a long hitbox swaps its bounds
	H.bound_width = 64
	H.bound_x = 0
	hb_state(H, "bounds 64 wide")
	H.bound_width = 96
	H.bound_x = -32
	H.moveToNullspace()
	regress_log("nullspace loc", "[H.loc] locs [length(H.locs)]")
	for(var/turf/T in block(locate(1, 1, 1), locate(10, 10, 1)))
		if(H in T.contents)
			regress_log("nullspace still in", "[T.x],[T.y]")
	var/obj/hb/medium/M = new(locate(5, 5, 1))
	hb_state(M, "medium 5,5")
	M.forceMove(locate(4, 4, 1))
	hb_state(M, "medium 4,4")

/atom/movable/proc/moveToNullspace()
	loc = null

/atom/movable/var/anchored = 0

// TGMC's doMove(): loc set, then Exited on the old loc and Entered on the new one by hand
/atom/movable/proc/forceMove(atom/destination)
	var/atom/oldloc = loc
	loc = destination
	if(oldloc && oldloc != destination)
		oldloc.Exited(src, 0)
	destination.Entered(src, oldloc)
