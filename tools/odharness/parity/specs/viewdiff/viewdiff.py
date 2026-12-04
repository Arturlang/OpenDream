"""Seeded random maps for view(), oview(), range(), orange(), viewers(), oviewers(), hearers() and ohearers().

Each case builds one map from its seed (turf walls, opaque objs, plain objs, mobs) and asks 8 questions with random
centers and ranges. After each question it changes the map near the center in the same tick (opacity on and off,
opaque objs moved, made, deleted or put in a mob, walls made and removed, turf opacity set, a viewer moved, an
appearance set) and asks the same question again. So a cache of view results that does not see a change gives a
different answer. The result is the length and a short md5 of each answer, in order: "len:md5 len:md5 ...".

Made to check that speed changes to the view code keep OD's results (run --od-only before and after and compare
results/viewdiff_od.txt). The BYOND golden shows how far OD is from BYOND here (OD has no lighting).
The random numbers come from a DM LCG small enough for BYOND's floats, so both engines build the same maps.
"""

HELPERS = r'''/turf/vd_wall
	name = "wall"
	opacity = 1

/obj/vd_block
	name = "block"
	opacity = 1

/obj/vd_thing
	name = "thing"

/mob/vd_mob
	name = "mob"

var/global/vd_s = 1
var/global/list/vd_walls
var/global/list/vd_opq
var/global/list/vd_blocks
var/global/list/vd_mobs
var/global/list/vd_all
var/global/vd_n = 0

// 1 to n
/proc/vd_rand(n)
	vd_s = (vd_s * 75 + 74) % 65537
	return (vd_s % n) + 1

/proc/vd_pick(list/L)
	if(!length(L))
		return null
	return L[vd_rand(L.len)]

/proc/vd_new(T, loc)
	var/atom/movable/O = new T(loc)
	vd_n++
	O.name = "[O.name][vd_n]"
	vd_all += O
	parity_track(O)
	return O

/proc/vd_spot()
	return locate(vd_rand(world.maxx), vd_rand(world.maxy), 1)

/proc/vd_wall(turf/T)
	if(istype(T, /turf/vd_wall))
		return
	vd_walls += new /turf/vd_wall(T)

/proc/vd_build(seed)
	vd_s = seed
	vd_n = 0
	vd_walls = list()
	vd_opq = list()
	vd_blocks = list()
	vd_mobs = list()
	vd_all = list()
	var/wallpct = list(0, 4, 12, 25, 40)[vd_rand(5)]
	for(var/y in 1 to world.maxy)
		for(var/x in 1 to world.maxx)
			var/r = vd_rand(100)
			var/turf/T = locate(x, y, 1)
			if(r <= wallpct)
				if(vd_rand(2) == 1)
					vd_wall(T)
				else
					vd_blocks += vd_new(/obj/vd_block, T)
			else if(r <= wallpct + 5)
				var/obj/O = vd_new(/obj/vd_thing, T)
				if(vd_rand(4) == 1)
					O.luminosity = vd_rand(4)
			else if(r <= wallpct + 9)
				var/mob/M = vd_new(/mob/vd_mob, T)
				M.see_in_dark = vd_rand(8)
				if(vd_rand(5) == 1)
					M.sight = list(SEE_TURFS, SEE_OBJS, SEE_MOBS, SEE_SELF, BLIND)[vd_rand(5)]
				vd_mobs += M
	// Something inside a mob, as a center
	var/mob/H = vd_pick(vd_mobs)
	if(H)
		vd_new(/obj/vd_thing, H)

/proc/vd_restore()
	for(var/turf/T in vd_walls)
		new /turf(T)
	for(var/turf/T in vd_opq)
		T.opacity = 0
	for(var/atom/movable/O in vd_all)
		del O
	vd_walls = null
	vd_opq = null
	vd_blocks = null
	vd_mobs = null
	vd_all = null

/proc/vd_center()
	switch(vd_rand(8))
		if(1, 2)
			if(vd_mobs.len)
				return vd_pick(vd_mobs)
		if(3)
			var/atom/movable/A = vd_pick(vd_all)
			if(A && !QDELETED_VD(A))
				return A
		// Opaque centers: the wall and corner rules then decide
		if(5)
			if(vd_walls.len)
				return vd_pick(vd_walls)
		if(6)
			var/obj/B = vd_pick(vd_blocks)
			if(B && isturf(B.loc))
				return B
		if(4)
			// An edge of the map
			if(vd_rand(2) == 1)
				return locate(list(1, world.maxx)[vd_rand(2)], vd_rand(world.maxy), 1)
			return locate(vd_rand(world.maxx), list(1, world.maxy)[vd_rand(2)], 1)
	return vd_spot()

/proc/QDELETED_VD(atom/movable/A)
	return isnull(A) || (!A.loc && !isturf(A))

/proc/vd_range()
	return list(0, 1, 2, 3, 4, 5, 7, 9, "15x15", "11x7", "3x9", "1x1", null)[vd_rand(13)]

/proc/vd_q(p, d, C)
	switch(p)
		if("view")
			return view(d, C)
		if("oview")
			return oview(d, C)
		if("range")
			return range(d, C)
		if("orange")
			return orange(d, C)
		if("viewers")
			return viewers(d, C)
		if("oviewers")
			return oviewers(d, C)
		if("hearers")
			return hearers(d, C)
		if("ohearers")
			return ohearers(d, C)

/proc/vd_d1(x)
	if(isnull(x))
		return "null"
	if(isarea(x))
		return "A"
	if(isturf(x))
		var/turf/T = x
		return "[T.name][T.x],[T.y]"
	if(ismovable(x))
		var/atom/movable/M = x
		return "[M.name]@[M.x],[M.y]"
	return "?"

/proc/vd_sig(L)
	if(!islist(L))
		return "nolist"
	var/list/P = list()
	for(var/x in L)
		P += vd_d1(x)
	return "[P.len]:[copytext(md5(jointext(P, " ")), 1, 7)]"

// Near the last center most of the time, so the change can matter to the question asked again
var/global/turf/vd_near

/proc/vd_nspot()
	if(!vd_near || vd_rand(4) == 1)
		return vd_spot()
	var/x = min(max(vd_near.x + vd_rand(9) - 5, 1), world.maxx)
	var/y = min(max(vd_near.y + vd_rand(9) - 5, 1), world.maxy)
	return locate(x, y, 1)

/proc/vd_npick(list/L)
	if(vd_near && vd_rand(4) != 1)
		var/list/close = list()
		for(var/atom/A in L)
			if(A.z == 1 && get_dist(A, vd_near) <= 4)
				close += A
		if(close.len)
			return vd_pick(close)
	return vd_pick(L)

/proc/vd_mutate()
	switch(vd_rand(13))
		if(1)
			var/obj/O = vd_npick(vd_blocks)
			if(O)
				O.opacity = !O.opacity
		if(2)
			var/obj/O = vd_pick(vd_blocks)
			if(O)
				O.loc = vd_nspot()
		if(3)
			vd_wall(vd_nspot())
		if(4)
			var/turf/T = vd_npick(vd_walls)
			if(T)
				vd_walls -= T
				new /turf(T)
		if(5)
			var/obj/O = vd_npick(vd_blocks)
			if(O)
				vd_blocks -= O
				vd_all -= O
				del O
		if(6)
			vd_blocks += vd_new(/obj/vd_block, vd_nspot())
		if(7)
			var/mob/M = vd_npick(vd_mobs)
			if(M)
				M.loc = vd_nspot()
		if(8)
			var/obj/O = vd_npick(vd_blocks)
			var/mob/M = vd_pick(vd_mobs)
			if(O && M)
				O.loc = (O.loc == M) ? vd_nspot() : M
		if(9)
			var/turf/T = vd_nspot()
			if(!istype(T, /turf/vd_wall))
				T.opacity = !T.opacity
				vd_opq |= T
		if(10)
			var/obj/O = vd_npick(vd_blocks)
			var/obj/P = locate(/obj/vd_thing) in vd_all
			if(O && P)
				O.appearance = P.appearance
		if(11)
			var/mob/M = vd_npick(vd_mobs)
			if(M)
				M.see_in_dark = vd_rand(8)
				M.sight ^= SEE_TURFS
		if(12)
			var/obj/O = vd_npick(vd_blocks)
			if(O)
				O.icon_state = "x[vd_rand(3)]"
		if(13)
			// Opacity from a mutable appearance
			var/obj/O = vd_npick(vd_all)
			if(isobj(O))
				var/mutable_appearance/MA = new(O)
				MA.opacity = !O.opacity
				O.appearance = MA

/proc/vd_run(seed, p)
	vd_build(seed)
	var/list/out = list()
	for(var/i in 1 to 8)
		var/atom/C = vd_center()
		var/d = vd_range()
		vd_near = C
		while(vd_near && !isturf(vd_near))
			vd_near = vd_near.loc
		out += vd_sig(vd_q(p, d, C))
		vd_mutate()
		// The same question again in the same tick, after the change
		out += vd_sig(vd_q(p, d, C))
	vd_near = null
	vd_restore()
	return jointext(out, " ")
'''

PROCS = ["view", "oview", "range", "orange", "viewers", "oviewers", "hearers", "ohearers"]


def build(s):
    s.define("PARITY_MAXX", 24)
    s.define("PARITY_MAXY", 24)
    s.define("PARITY_MAXZ", 1)
    s.define("PARITY_VIEW", 7)
    s.dm(HELPERS)
    for seed in range(1, 101):
        for p in PROCS:
            s.case(p, f'vd_run({seed * 997 % 65537}, "{p}")')
