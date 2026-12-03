"""Atoms wider than a tile (TGMC multi-tile doors: bound_width/bound_height 64 set from dir in New).

BYOND lists such an atom in the contents of every turf it covers, so turf.Enter() (and TGMC's own
/turf/Enter, which loops over contents and asks Cross()) blocks a mob on the second tile too, and an
opaque one hides what is behind its second tile.
"""

HELPERS = r'''/obj/bigatom_wide
	bound_width = 64

/obj/bigatom_tall
	bound_height = 64

// TGMC /obj/machinery/door handle_multidoor()
/obj/bigatom_door
	density = 1
	opacity = 1
	dir = EAST
	var/width = 2

/obj/bigatom_door/New(loc, d)
	..()
	if(d)
		dir = d
	if(dir in list(EAST, WEST))
		bound_width = width * world.icon_size
		bound_height = world.icon_size
	else
		bound_width = world.icon_size
		bound_height = width * world.icon_size

var/global/list/bigatom_log = list()

/obj/bigatom_door/logged/Cross(atom/movable/O)
	. = ..()
	bigatom_log += "[name].Cross=[.]"

/obj/bigatom_door/logged/Crossed(atom/movable/O)
	bigatom_log += "[name].Crossed"

/obj/bigatom_door/logged/Uncross(atom/movable/O)
	. = ..()
	bigatom_log += "[name].Uncross=[.]"

/obj/bigatom_door/logged/Uncrossed(atom/movable/O)
	bigatom_log += "[name].Uncrossed"

/mob/bigatom_m
	density = 1
	var/list/bumped

/mob/bigatom_m/Bump(atom/A)
	if(!bumped)
		bumped = list()
	bumped += A.name
	bigatom_log += "Bump([A.name])"

/proc/bigatom_names(x, y)
	var/list/L = list()
	for(var/atom/movable/M in locate(x, y, 1))
		L += M.name
	return L

/proc/bigatom_sdesc(list/L)
	var/list/out = list()
	for(var/atom/A in L)
		out += isturf(A) ? "[A.x],[A.y]" : "[A.name]"
	return out

/proc/bigatom_new(type, x, y, name, d)
	var/atom/movable/M = parity_track(new type(locate(x, y, 1), d))
	M.name = name
	return M

// TGMC /turf/Enter: Cross() of each thing in contents
/proc/bigatom_tgmc_enter(turf/T, atom/movable/mover)
	for(var/atom/movable/thing in T.contents)
		if(thing == mover || thing == mover.loc)
			continue
		if(!thing.Cross(mover))
			return thing.name
	return "pass"

/proc/bigatom_sees(mob/M, x, y)
	var/turf/T = locate(x, y, 1)
	return (T in view(5, M))

/proc/bigatom_enter(x, y, atom/movable/M)
	var/turf/T = locate(x, y, 1)
	return T.Enter(M, M.loc)

/proc/bigatom_step(dx, dy, d, list/pre)
	var/obj/A = bigatom_new(/obj/bigatom_door, 5, 5, "door")
	if(pre)
		for(var/v in pre)
			A.vars[v] = pre[v]
	var/mob/bigatom_m/M = bigatom_new(/mob/bigatom_m, dx, dy, "m")
	var/r = step(M, d)
	return list(r, M.x, M.y, M.bumped)
'''

ROUND = "list(bigatom_names(5, 5), bigatom_names(6, 5), bigatom_names(4, 5), bigatom_names(5, 6), bigatom_names(5, 4), bigatom_names(6, 6))"


def build(s):
    s.dm(HELPERS)
    N = 'bigatom_new'

    # Which turfs list the atom
    s.body("contents", [f'{N}(/obj/bigatom_wide, 5, 5, "A")'], ROUND)
    s.body("contents", [f'{N}(/obj/bigatom_tall, 5, 5, "A")'], ROUND)
    s.body("contents", [f'var/obj/A = {N}(/obj, 5, 5, "A")', "A.bound_width = 64", "A.bound_height = 64"], ROUND)
    s.body("contents", [f'var/obj/A = {N}(/obj, 5, 5, "A")', "A.bound_width = 64", "var/L1 = bigatom_names(6, 5)",
                        "A.bound_width = 32"], "list(L1, bigatom_names(6, 5))")
    for d in ("EAST", "WEST", "NORTH", "SOUTH"):
        s.body("contents", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door", {d})'], f"list(A.locs, {ROUND})")
    s.body("contents", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', "A.loc = locate(2, 2, 1)"],
           "list(bigatom_names(6, 5), bigatom_names(2, 2), bigatom_names(3, 2))")
    s.body("contents", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', "A.x = 7"],
           "list(bigatom_names(6, 5), bigatom_names(7, 5), bigatom_names(8, 5))")
    s.body("contents", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', "var/r = A.Move(locate(5, 6, 1))"],
           "list(r, A.x, A.y, bigatom_names(6, 5), bigatom_names(5, 6), bigatom_names(6, 6))")
    s.body("contents", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', "var/r = step(A, WEST)"],
           "list(r, A.x, bigatom_names(4, 5), bigatom_names(5, 5), bigatom_names(6, 5))")
    s.body("contents", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', f'var/mob/M = {N}(/mob, 8, 8, "m")', "A.loc = M"],
           "list(bigatom_names(5, 5), bigatom_names(6, 5), A.locs)")
    s.body("contents", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', "del A"], "bigatom_names(6, 5)")
    s.body("contents", [f'{N}(/obj/bigatom_door, 10, 5, "door")'], "list(bigatom_names(10, 5), bigatom_names(9, 5))")
    s.body("contents", [f'{N}(/obj/bigatom_door, 9, 5, "door", NORTH)', f'{N}(/obj/bigatom_wide, 9, 10, "A")'],
           "list(bigatom_names(9, 6), bigatom_names(10, 10), bigatom_names(10, 9))")
    # Order among the second turf's own contents
    s.body("contents order", [f'{N}(/obj, 6, 5, "B")', f'{N}(/obj/bigatom_door, 5, 5, "door")', f'{N}(/obj, 6, 5, "C")'],
           "bigatom_names(6, 5)")
    s.body("contents order", [f'{N}(/obj/bigatom_door, 5, 5, "door")', f'{N}(/obj, 6, 5, "B")', f'{N}(/mob, 6, 5, "M")'],
           "bigatom_names(6, 5)")
    s.body("contents order", [f'{N}(/obj/bigatom_door, 5, 5, "door")', f'{N}(/obj, 5, 5, "B")'],
           "list(bigatom_names(5, 5), bigatom_names(6, 5))")
    # in, locate, len, Find, index
    s.body("contents in", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', "var/turf/T = locate(6, 5, 1)"],
           "list(A in T, A in T.contents, locate(/obj/bigatom_door) in T, T.contents.len, T.contents.Find(A), A.loc == T)")
    s.body("contents in", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', f'{N}(/obj, 6, 5, "B")', "var/turf/T = locate(6, 5, 1)"],
           "list(T.contents.len, T.contents[1]:name, T.contents[T.contents.len]:name)")
    s.body("contents in", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', "var/n = 0", "for(var/obj/O in locate(6, 5, 1))", "\tn++"],
           "n")

    s.body("contents in", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', "var/area/R = locate(/area)", "var/n = 0",
                           "for(var/obj/O in R)", "\tn++"], "list(n, A in R, R.contents.Find(A) > 0)")
    s.body("contents in", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', f'var/obj/B = {N}(/obj, 5, 5, "B")'],
           "list(bigatom_sdesc(bounds(B)), bigatom_sdesc(obounds(B)), bigatom_sdesc(bounds(locate(6, 5, 1))))")

    # A mob walking in with step() (door covers 5,5 and 6,5)
    for (x, y, d) in ((7, 5, "WEST"), (6, 6, "SOUTH"), (6, 4, "NORTH"), (4, 5, "EAST"), (5, 6, "SOUTH"), (7, 6, "SOUTHWEST")):
        s.case("step into", f"bigatom_step({x}, {y}, {d})")
    s.case("step into", 'bigatom_step(7, 5, WEST, list("density" = 0))')
    s.body("step into", [f'{N}(/obj/bigatom_door, 5, 5, "door", NORTH)', f'var/mob/bigatom_m/M = {N}(/mob/bigatom_m, 5, 7, "m")', "var/r = step(M, SOUTH)"],
           "list(r, M.y, M.bumped)")
    s.body("step into", [f'var/obj/A = {N}(/obj, 5, 5, "A")', "A.density = 1", "A.bound_width = 64",
                         f'var/mob/bigatom_m/M = {N}(/mob/bigatom_m, 7, 5, "m")', "var/r = step(M, WEST)"],
           "list(r, M.x, M.bumped)")
    s.body("step into", [f'{N}(/obj/bigatom_door, 5, 5, "door")', f'var/mob/M = {N}(/mob, 7, 5, "m")'],
           "list(bigatom_enter(6, 5, M), bigatom_tgmc_enter(locate(6, 5, 1), M), bigatom_tgmc_enter(locate(7, 5, 1), M))")

    lg = [f'var/obj/A = {N}(/obj/bigatom_door/logged, 5, 5, "door")', "bigatom_log = list()"]
    s.body("hooks", lg + [f'var/mob/bigatom_m/M = {N}(/mob/bigatom_m, 7, 5, "m")', "var/r = step(M, WEST)"],
           "list(r, M.x, bigatom_log.Copy())")
    s.body("hooks", lg + [f'var/mob/bigatom_m/M = {N}(/mob/bigatom_m, 7, 5, "m")', "var/r = bigatom_enter(6, 5, M)"],
           "list(r, bigatom_log.Copy())")
    s.body("hooks", lg + ["A.density = 0", f'var/mob/bigatom_m/M = {N}(/mob/bigatom_m, 7, 5, "m")', "var/r = step(M, WEST)"],
           "list(r, M.x, bigatom_log.Copy())")
    s.body("hooks", lg + ["A.density = 0", f'var/mob/bigatom_m/M = {N}(/mob/bigatom_m, 6, 5, "m")', "var/r = step(M, EAST)"],
           "list(r, M.x, bigatom_log.Copy())")
    s.body("hooks", lg + ["A.density = 0", f'var/mob/bigatom_m/M = {N}(/mob/bigatom_m, 6, 5, "m")', "var/r = step(M, WEST)"],
           "list(r, M.x, bigatom_log.Copy())")

    # Opacity: viewer at 6,2 looks north past the door's second tile
    view = "list(bigatom_sees(M, 6, 7), bigatom_sees(M, 5, 7), bigatom_sees(M, 7, 7), bigatom_sees(M, 6, 5), A in view(5, M))"
    s.body("view", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', f'var/mob/M = {N}(/mob, 6, 2, "m")'], view)
    s.body("view", [f'var/obj/A = {N}(/obj/bigatom_door, 4, 5, "door")', f'var/mob/M = {N}(/mob, 6, 2, "m")'], view)
    s.body("view", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")', "A.opacity = 0", f'var/mob/M = {N}(/mob, 6, 2, "m")'], view)
    s.body("view", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door", NORTH)', f'var/mob/M = {N}(/mob, 5, 2, "m")'],
           "list(bigatom_sees(M, 5, 7), bigatom_sees(M, 5, 6), bigatom_sees(M, 6, 7), A in view(5, M))")
    s.body("view", [f'var/obj/A = {N}(/obj/bigatom_door, 5, 5, "door")'],
           "list(A in range(0, locate(6, 5, 1)), A in orange(0, locate(6, 5, 1)), A in range(0, locate(7, 5, 1)))")
