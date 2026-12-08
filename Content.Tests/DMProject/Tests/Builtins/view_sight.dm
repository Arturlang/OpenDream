// Values from BYOND 516.1686 (passes there). view() and oview() of a mob use its sight: BLIND sees nothing,
// SEE_THRU or SEE_MOBS|SEE_OBJS|SEE_TURFS see through opaque things, SEE_OBJS / SEE_MOBS show invisible objs / mobs
// (up to 100). range() ignores sight and see_invisible: it hides invisibility 101 only.
/world
	maxx = 11
	maxy = 11
	maxz = 1

/obj/vs_wall
	opacity = 1
/obj/vs_front
/obj/vs_behind
/obj/vs_inv30
	invisibility = 30
/obj/vs_inv101
	invisibility = 101
/mob/vs_inv30
	invisibility = 30
/mob/vs_viewer
/obj/vs_box
/obj/vs_held

/mob/vs_viewer/proc/usr_view()
	return view(3)

/proc/vs_types(list/L)
	var/list/out = list()
	for(var/atom/A in L)
		if(!isturf(A) && !isarea(A))
			out += "[A.type]"
	return out.Join(";")

/proc/RunTest()
	world.maxx = 11
	world.maxy = 11
	world.maxz = 1
	for(var/y in 1 to 11)
		new /obj/vs_wall(locate(7, y, 1))
	var/mob/vs_viewer/V = new(locate(5, 5, 1))
	var/obj/vs_front/front = new(locate(4, 5, 1))
	var/obj/vs_behind/behind = new(locate(8, 5, 1))
	var/obj/vs_inv30/inv30 = new(locate(4, 4, 1))
	var/obj/vs_inv101/inv101 = new(locate(4, 3, 1))
	var/mob/vs_inv30/minv30 = new(locate(3, 4, 1))
	var/turf/far = locate(8, 6, 1)

	// No flag
	ASSERT(front in view(3, V))
	ASSERT(!(behind in view(3, V)))
	ASSERT(!(far in view(3, V)))
	ASSERT(!(inv30 in view(3, V)))
	// range() lists invisible atoms up to 100 for any see_invisible
	ASSERT(inv30 in range(3, V))
	ASSERT(minv30 in range(3, V))
	ASSERT(!(inv101 in range(3, V)))

	// BLIND: nothing, in each form; range() and other centers do not change
	V.sight = BLIND
	ASSERT(length(view(3, V)) == 0)
	ASSERT(length(oview(3, V)) == 0)
	ASSERT(length(view(V, 3)) == 0)
	ASSERT(length(view(0, V)) == 0)
	ASSERT(length(view("3x5", V)) == 0)
	usr = V
	ASSERT(length(V.usr_view()) == 0)
	V.sight = 0
	ASSERT(front in V.usr_view())
	V.sight = BLIND
	usr = null
	ASSERT(!(locate(/obj/vs_front) in view(3, V)))
	for(var/obj/O in view(3, V))
		CRASH("blind view has [O.type]")
	ASSERT(behind in range(3, V))
	ASSERT(V in view(3, V.loc))
	ASSERT(front in view(3, V.loc))
	V.sight = BLIND|SEE_THRU
	ASSERT(length(view(3, V)) == 0)

	// SEE_THRU: through the wall, see_invisible still counts
	V.sight = SEE_THRU
	ASSERT(behind in view(3, V))
	ASSERT(far in view(3, V))
	ASSERT(!(inv30 in view(3, V)))
	ASSERT(locate(/obj/vs_behind) in view(3, V))
	// Same order as range(), less the invisible ones
	var/list/R = range(3, V) - inv30 - minv30
	var/list/X = view(3, V)
	ASSERT(length(R) == length(X))
	for(var/i in 1 to length(R))
		ASSERT(R[i] == X[i])
	ASSERT(behind in oview(3, V))
	ASSERT(!(V in oview(3, V)))

	// One or two of SEE_MOBS/SEE_OBJS/SEE_TURFS: not through the wall; SEE_OBJS shows invisible objs, SEE_MOBS mobs
	V.sight = SEE_MOBS|SEE_OBJS
	ASSERT(!(behind in view(3, V)))
	ASSERT(!(far in view(3, V)))
	ASSERT(inv30 in view(3, V))
	ASSERT(minv30 in view(3, V))
	ASSERT(!(inv101 in view(3, V)))
	V.sight = SEE_OBJS
	ASSERT(inv30 in view(3, V))
	ASSERT(!(minv30 in view(3, V)))
	V.sight = SEE_TURFS
	ASSERT(!(far in view(3, V)))
	ASSERT(!(inv30 in view(3, V)))

	// All three: the whole rect
	V.sight = SEE_MOBS|SEE_OBJS|SEE_TURFS
	ASSERT(behind in view(3, V))
	ASSERT(far in view(3, V))
	ASSERT(inv30 in view(3, V))
	ASSERT(!(inv101 in view(3, V)))
	ASSERT(length(view(3, V)) == length(range(3, V)))

	// see_invisible 101 shows invisibility 101 in view(), not in range()
	V.sight = 0
	V.see_invisible = 101
	ASSERT(inv101 in view(3, V))
	ASSERT(!(inv101 in range(3, V)))
	V.see_invisible = 0

	// BLIND in a container: the container only; on no map: the mob only (oview: nothing)
	var/obj/vs_box/box = new(locate(5, 5, 1))
	new /obj/vs_held(box)
	V.loc = box
	V.sight = BLIND
	ASSERT(vs_types(view(3, V)) == "/obj/vs_box")
	ASSERT(vs_types(oview(3, V)) == "/obj/vs_box")
	V.sight = 0
	ASSERT(vs_types(view(3, V)) == "/obj/vs_box;/obj/vs_held;/mob/vs_viewer")
	V.loc = null
	V.sight = BLIND
	ASSERT(vs_types(view(3, V)) == "/mob/vs_viewer")
	ASSERT(length(oview(3, V)) == 0)
