// OpenDream only (golden by hand): a movement key held through the door of a flying ship turned upside down and at
// odd angles. Six 9x9 ships (still, still off whole tiles, two drifting, two turning) with two holes and two open
// airlocks; a mob at each door. Keys as /tg/'s keyLoop sends them: get_step() each tick the key is down, Move() with
// od_step_dir() a step each DELAY ticks, and /tg/'s Move() makes a diagonal move two straight step()s. Each walk in
// must board and never leave by that door again; each walk out must leave and never come back on; the facing never
// points back the way the walk came.
// Phases: in (key nearest the way in), incard (nearest straight key), indiag (nearest diagonal key), intap (a press
// every 5 ticks: only the step that boards is checked), inbump (a tile beside: walks into the hull, never turns away),
// indrift (drifts in, lands; steps only on the deck), out, outdiag, outdrift (drifts off after the step), outtap.
// Before (OpenDream dc9bd438): the straight halves of a diagonal key step took the key's place and ended its latch
// (in, out, in; 180 to 210 degrees), a drift that landed on the deck made no latch (thrown back out), a body gliding
// off a moving deck was landed back on it. The sweep tool: E:/ToolData/AI-tools/opendream/board.

/world
	maxx = 120
	maxy = 90
	turf = /turf/space
	fps = 40

/turf/space
/turf/floor
/turf/wall
	density = 1
	opacity = 1

/obj/var/anchored = 0
/obj/airlock
	anchored = 1

/mob/w
	density = 1
	var/list/rec
	var/fail_note

/mob/w/Cross(atom/movable/M)
	if(istype(M, /mob/w))
		return TRUE
	return ..()

// As /tg/'s Move(): a diagonal move is two straight step()s; the facing is the move's dir after it
/mob/w/Move(atom/newloc, direct)
	if(!newloc || newloc == loc)
		return FALSE
	if(direct & (direct - 1))
		var/ns = direct & (NORTH | SOUTH)
		var/ew = direct & (EAST | WEST)
		if(step(src, ns))
			return step(src, ew)
		if(step(src, ew))
			return step(src, ns)
		return FALSE
	. = ..()
	if(. && dir != direct)
		dir = direct

#ifndef KEYLOOP_OLD
// /tg/'s keyLoop: the step in the dir OpenDream gives (a held key keeps its world way across a hull edge); after a
// step onto another level the mob faces that way in the new level's frame
/proc/key_step(mob/w/M, datum/od_grid/S, key)
	var/turf/T = get_step(M, key)
	var/d = od_step_dir(M, key)
	var/z = M.z
#ifdef BOARD_DEBUG
	var/from = "[M.x],[M.y],[M.z]"
#endif
	M.Move(T, d)
	if(M.z != z)
		M.dir = frame_dir(S, d, z, M.z)
#ifdef BOARD_DEBUG
	world.log << "KS [world.time] key [key] at [from] T [T ? "[T.x],[T.y],[T.z]" : "-"] d [d] -> [M.x],[M.y],[M.z]:[M.dir]"
#endif
#else
// keyLoop as /tg/ had it: a step onto another level is given the dir in that level's frame
/proc/key_step(mob/w/M, datum/od_grid/S, key)
	var/turf/T = get_step(M, key)
	var/d = od_step_dir(M, key)
	if(T && T.z != M.z)
		d = frame_dir(S, d, M.z, T.z)
	M.Move(T, d)
#endif

#ifndef BOARD_ANGLES
#define BOARD_ANGLES list(180, 198, 210, 168, 153)
#endif
#ifndef BOARD_PHASES
#define BOARD_PHASES list("in", "incard", "indiag", "intap", "inbump", "indrift", "out", "outdiag", "outdrift", "outtap")
#endif
#define DELAY 2

var/list/ships = list()
var/list/CENTRES = list(list(20, 22), list(60, 22), list(100, 22), list(20, 66), list(60, 66), list(100, 66))
// Place offset x, y, velocity x, y (tiles a second), turn (degrees a second)
var/list/MOTION = list(list(0, 0, 0, 0, 0), list(0.37, 0.21, 0, 0, 0), list(0, 0, 0.6, 0.4, 0),
	list(0.3, 0.1, -0.5, -0.7, 0), list(0, 0, 0, 0, 16), list(0.2, 0.4, 0.4, -0.3, -14))
var/list/MOTION_NAME = list("still", "still-off", "drift", "drift2", "turn", "turn-drift")
// Door: offset from the pivot, the way out (ship frame)
var/list/OPEN = list(list(-4, -1, -1, 0), list(-2, 4, 0, 1), list(4, 1, 1, 0), list(2, -4, 0, -1))
var/list/OPEN_NAME = list("W hole", "N hole", "E lock", "S lock")
var/list/mobs = list()
var/running = 0
var/walks = 0
var/list/fails = list()
var/misses = 0

/proc/rt(v)
	return round(v + 0.5 + 0.0001)

/proc/dvec(d)
	return list((d & EAST) ? 1 : ((d & WEST) ? -1 : 0), (d & NORTH) ? 1 : ((d & SOUTH) ? -1 : 0))

/proc/rot(vx, vy, a)
	return list(vx * cos(a) - vy * sin(a), vx * sin(a) + vy * cos(a))

/proc/vdir(vx, vy)
	var/list/dirs = list(EAST, NORTHEAST, NORTH, NORTHWEST, WEST, SOUTHWEST, SOUTH, SOUTHEAST)
	var/i = round((arctan(vx, vy) + 22.5) / 45) % 8
	if(i < 0)
		i += 8
	return dirs[i + 1]

/proc/vdiag(vx, vy)
	var/list/dirs = list(NORTHEAST, NORTHWEST, SOUTHWEST, SOUTHEAST)
	var/i = round(arctan(vx, vy) / 90) % 4
	if(i < 0)
		i += 4
	return dirs[i + 1]

/proc/vcard(vx, vy)
	var/list/dirs = list(EAST, NORTH, WEST, SOUTH)
	var/i = round((arctan(vx, vy) + 45) / 90) % 4
	if(i < 0)
		i += 4
	return dirs[i + 1]

/proc/s2h(datum/od_grid/S, i, rx, ry)
	var/list/v = rot(rx, ry, S.angle)
	return list(S.x + v[1], S.y + v[2])

/proc/hull_at(datum/od_grid/S, hx, hy)
	var/turf/H = locate(hx, hy, 1)
	if(!H)
		return null
	var/turf/T = S.get_ship_turf(H)
	return (T && !istype(T, /turf/space)) ? T : null

/proc/door(i, j)
	var/list/c = CENTRES[i]
	var/list/o = OPEN[j]
	var/datum/od_grid/S = ships[i]
	return locate(c[1] + o[1], c[2] + o[2], S.ship_z)

/proc/build()
	for(var/i in 1 to 6)
		var/list/c = CENTRES[i]
		for(var/turf/T in block(locate(c[1] - 4, c[2] - 4, 1), locate(c[1] + 4, c[2] + 4, 1)))
			if(abs(T.x - c[1]) == 4 || abs(T.y - c[2]) == 4)
				new /turf/wall(T)
			else
				new /turf/floor(T)
		for(var/j in 1 to 4)
			var/list/o = OPEN[j]
			var/turf/D = new /turf/floor(locate(c[1] + o[1], c[2] + o[2], 1))
			if(j > 2)
				new /obj/airlock(D)
		var/datum/od_grid/S = new /datum/od_grid(locate(c[1] - 4, c[2] - 4, 1), locate(c[1] + 4, c[2] + 4, 1))
		S.max_speed = 8
		S.damping = 0
		S.undock()
		ships += S
		for(var/j in 1 to 4)
			mobs += new /mob/w(locate(2 + i * 3 + j, 88, 1))

/proc/pose_all(a)
	for(var/i in 1 to 6)
		var/datum/od_grid/S = ships[i]
		var/list/c = CENTRES[i]
		var/list/m = MOTION[i]
		S.set_input()
		S.place(c[1] + m[1], c[2] + m[2], a)
		S.set_velocity(m[3], m[4], m[5])

// A host tile n straight key steps out from door D (the steps before D in space): null if none
/proc/find_start(datum/od_grid/S, i, j, key)
	var/list/o = OPEN[j]
	var/turf/D = door(i, j)
	var/list/kv = dvec(key)
	var/list/dw = s2h(S, i, o[1], o[2])
	for(var/n in list(3, 2))
		var/bx = rt(dw[1] - n * kv[1])
		var/by = rt(dw[2] - n * kv[2])
		for(var/dy in list(0, -1, 1))
			for(var/dx in list(0, -1, 1))
				var/hx = bx + dx
				var/hy = by + dy
				var/ok = !hull_at(S, hx, hy)
				for(var/m in 1 to n)
					if(ok && m < n && hull_at(S, hx + m * kv[1], hy + m * kv[2]))
						ok = 0
					// A diagonal step is two straight ones (/tg/): one of the tiles between must let it by
					if(ok && kv[1] && kv[2])
						var/turf/A = hull_at(S, hx + (m - 1) * kv[1], hy + m * kv[2])
						var/turf/B = hull_at(S, hx + m * kv[1], hy + (m - 1) * kv[2])
						if(A && A != D && B && B != D)
							ok = 0
				if(ok && hull_at(S, hx + n * kv[1], hy + n * kv[2]) == D)
					return locate(hx, hy, 1)
	return null

// A host tile a tile to the side of a start: the straight key walk hits the hull beside door j, not the door
/proc/bump_start(datum/od_grid/S, i, j, key)
	var/turf/start = find_start(S, i, j, key)
	if(!start)
		return null
	var/turf/D = door(i, j)
	var/list/kv = dvec(key)
	for(var/side in list(1, -1))
		var/hx = start.x - kv[2] * side
		var/hy = start.y + kv[1] * side
		for(var/n in 1 to 4)
			var/turf/H = hull_at(S, hx + n * kv[1], hy + n * kv[2])
			if(!H)
				continue
			if(H != D && H.density && !hull_at(S, hx, hy))
				return locate(hx, hy, 1)
			break
	return null

/proc/check_bump(mob/w/M, datum/od_grid/S, i, j, label)
	var/list/rec = M.rec
	var/list/in_w = rot(-OPEN[j][3], -OPEN[j][4], S.angle)
	var/turf/D = door(i, j)
	for(var/k in 2 to rec.len)
		if(rec[k][1])
			// A straight half of the diagonal can slide into the door: that is a way in
			var/near = 0
			for(var/jj in 1 to 4)
				D = door(i, jj)
				if(abs(rec[k][2] - D.x) <= 1 && abs(rec[k][3] - D.y) <= 1)
					near = 1
			if(!near)
				note(label, "went through the hull wall; path [path_text(rec)]")
			return
		var/list/hv = dvec(rec[k][4])
		in_w = rot(-OPEN[j][3], -OPEN[j][4], rec[k][5])
		// A moving hull may push it
		if(i <= 2 && hv[1] * in_w[1] + hv[2] * in_w[2] < -0.4)
			note(label, "turned away from the hull it walks into (dir [rec[k][4]]); path [path_text(rec)]")
			return

// The key's world dir in level to_z's frame (as /tg/'s od_frame_dir)
/proc/frame_dir(datum/od_grid/S, d, from_z, to_z)
	if(from_z == to_z)
		return d
	var/turn = (from_z == S.ship_z ? S.angle : 0) - (to_z == S.ship_z ? S.angle : 0)
	var/list/v = dvec(d)
	var/list/w = rot(v[1], v[2], turn)
	return vdir(w[1], w[2])

/proc/walk_mob(mob/w/M, datum/od_grid/S, key, ticks, mode, drift_off)
	set waitfor = FALSE
	running++
	M.rec = list()
	var/last = -100
	for(var/t in 1 to ticks)
		M.rec += list(list(M.z == S.ship_z, M.x, M.y, M.dir, S.angle))
		if(mode != "tap" || t % 5 == 1)
			// keyLoop asks get_step() each tick; Move() only when the move delay is over and there is a grip
			if(t - last >= DELAY && (!od_drift_info(M) || M.z == S.ship_z))
				if(M.z == S.ship_z && od_drift_info(M))
					od_drift_stop(M) // On the deck: /tg/'s gravity ends the drift
				var/fz = M.z
				key_step(M, S, key)
				last = t
				if(drift_off && fz == S.ship_z && M.z != fz)
					var/list/v = dvec(M.dir)
					var/n = sqrt(v[1] * v[1] + v[2] * v[2])
					od_drift(M, 2 * v[1] / n, 2 * v[2] / n)
			else
				get_step(M, key)
#ifdef BOARD_DEBUG
			world.log << "WT [world.time] [M.x],[M.y],[M.z] key [key] osd [od_step_dir(M, key)] drift [od_drift_info(M) ? 1 : 0]"
#endif
		M.rec += list(list(M.z == S.ship_z, M.x, M.y, M.dir, S.angle))
		sleep(world.tick_lag)
	od_drift_stop(M)
	running--

// The way in (ship frame) of door j
/proc/inward(j)
	var/list/o = OPEN[j]
	return list(-o[3], -o[4])

/proc/note(label, text)
	fails += "[label]: [text]"

/proc/miss(label, text)
	misses++
	world.log << "BOARDMISS [label]: [text]"

/proc/check_in(mob/w/M, datum/od_grid/S, i, j, label, tap, must, drift)
	var/list/rec = M.rec
	var/first = 0
	for(var/k in 1 to rec.len)
		if(rec[k][1])
			first = k
			break
	// A key toward a still hull never turns the mob away from it (a moving hull may push it; a drift's own steps
	// face their way; the first record is the facing before the walk)
	var/list/in_w = rot(-OPEN[j][3], -OPEN[j][4], S.angle)
	for(var/k in 2 to (drift || !must ? 0 : (first ? first - 1 : rec.len)))
		var/list/hv = dvec(rec[k][4])
		in_w = rot(-OPEN[j][3], -OPEN[j][4], rec[k][5])
		if(hv[1] * in_w[1] + hv[2] * in_w[2] < -0.4)
			note(label, "turned away from the ship before boarding (dir [rec[k][4]]); path [path_text(rec)]")
			break
	if(!first)
		if(must)
			note(label, "never boarded; path [path_text(rec)]")
		else
			miss(label, "not boarded (moving ship); path [path_text(rec)]")
		return
	var/turf/D = door(i, j)
	if(rec[first][2] != D.x || rec[first][3] != D.y)
		// Past the door's corner onto a deck tile beside it: the turned hull's corner, not a wrong way
		if(abs(rec[first][2] - D.x) <= 1 && abs(rec[first][3] - D.y) <= 1)
			miss(label, "boarded past the door's corner; path [path_text(rec)]")
		else
			note(label, "boarded at [rec[first][2]],[rec[first][3]], not the door [D.x],[D.y]; path [path_text(rec)]")
	if(tap)
		return
	for(var/k in first to rec.len)
		if(!rec[k][1])
			// Out through the door it came in by (a long walk may cross the deck to another door)
			if(abs(rec[k - 1][2] - D.x) <= 1 && abs(rec[k - 1][3] - D.y) <= 1)
				note(label, "back off the ship at tick [k]; path [path_text(rec)]")
			return
	var/list/last = rec[rec.len]
	if(last[2] == D.x && last[3] == D.y && first < rec.len - 8)
		note(label, "stuck in the door; path [path_text(rec)]")
	var/list/in_v = inward(j)
	var/list/fv = dvec(last[4])
	if(fv[1] * in_v[1] + fv[2] * in_v[2] < 0)
		note(label, "faces back out (dir [last[4]]); path [path_text(rec)]")

/proc/check_out(mob/w/M, datum/od_grid/S, i, j, label, tap, drift)
	var/list/rec = M.rec
	var/first = 0
	for(var/k in 1 to rec.len)
		if(!rec[k][1])
			first = k
			break
	if(!first)
		note(label, "never left the ship; path [path_text(rec)]")
		return
	if(tap)
		return
	for(var/k in first to rec.len)
		if(rec[k][1])
			note(label, "back on the ship at tick [k]; path [path_text(rec)]")
			return
	var/list/last = rec[rec.len]
	if(hull_at(S, last[2], last[3]))
		note(label, "ends under the hull; path [path_text(rec)]")
	var/list/o = OPEN[j]
	var/list/out_w = rot(o[3], o[4], S.angle)
	// A drift's own steps face their way: only the step off is checked then
	var/list/face = drift ? rec[first] : last
	var/list/fv = dvec(face[4])
	if(fv[1] * out_w[1] + fv[2] * out_w[2] < -0.4)
		note(label, "faces back in (dir [face[4]]); path [path_text(rec)]")

/proc/path_text(list/rec)
	var/list/parts = list()
	var/list/prev
	for(var/list/r in rec)
		if(prev && prev[1] == r[1] && prev[2] == r[2] && prev[3] == r[3] && prev[4] == r[4])
			continue
		parts += "[r[1] ? "s" : "h"][r[2]],[r[3]]:[r[4]]"
		prev = r
	return jointext(parts, " ")

/proc/wait_all()
	while(running > 0)
		sleep(world.tick_lag)

/proc/phase(a, ph)
	sleep(world.tick_lag * 5) // Keys of the last phase let go
	pose_all(a)
	var/list/todo = list()
	for(var/i in 1 to 6)
		var/datum/od_grid/S = ships[i]
		for(var/j in 1 to 4)
			var/mob/w/M = mobs[(i - 1) * 4 + j]
			od_drift_stop(M)
			var/list/o = OPEN[j]
			var/label = "a [a] [MOTION_NAME[i]] [OPEN_NAME[j]] [ph]"
			var/list/in_w = rot(-o[3], -o[4], S.angle)
			if(ph == "in" || ph == "incard" || ph == "intap" || ph == "indiag")
				var/key = ph == "incard" ? vcard(in_w[1], in_w[2]) : (ph == "indiag" ? vdiag(in_w[1], in_w[2]) : vdir(in_w[1], in_w[2]))
				var/turf/start = find_start(S, i, j, key)
				if(!start)
					miss(label, "no start")
					continue
				M.loc = start
				todo += list(list(M, S, i, j, label, key))
			else if(ph == "inbump")
				var/key = vdir(in_w[1], in_w[2])
				var/turf/start = bump_start(S, i, j, key)
				if(!start)
					miss(label, "no start")
					continue
				M.loc = start
				todo += list(list(M, S, i, j, label, key))
			else if(ph == "indrift")
				var/list/dw = s2h(S, i, o[1], o[2])
				var/turf/start = locate(rt(dw[1] - 2 * in_w[1]), rt(dw[2] - 2 * in_w[2]), 1)
				if(hull_at(S, start.x, start.y))
					miss(label, "no start")
					continue
				M.loc = start
				var/vx = dw[1] - start.x
				var/vy = dw[2] - start.y
				var/n = sqrt(vx * vx + vy * vy)
				// With the hull's velocity at the start (as a body that left the moving ship), 1.5 t/s at the door
				var/list/m = MOTION[i]
				var/w_rad = m[5] * 3.14159265 / 180
				todo += list(list(M, S, i, j, label, vdir(in_w[1], in_w[2]),
					list(m[3] - w_rad * (start.y - S.y) + 1.5 * vx / n, m[4] + w_rad * (start.x - S.x) + 1.5 * vy / n)))
			else if(ph == "outdiag")
				// A tile in and a tile along the wall; the diagonal key out and back along reaches the door
				var/list/c = CENTRES[i]
				M.loc = locate(c[1] + o[1] - o[3] - o[4], c[2] + o[2] - o[4] + o[3], S.ship_z)
				todo += list(list(M, S, i, j, label, vdir(o[3] + o[4], o[4] - o[3])))
			else
				var/list/c = CENTRES[i]
				M.loc = locate(c[1] + o[1] - 2 * o[3], c[2] + o[2] - 2 * o[4], S.ship_z)
				todo += list(list(M, S, i, j, label, vdir(o[3], o[4])))
	// Not in the tick of the put: a drift that starts then counts as a step off the ship it came from
	sleep(world.tick_lag * 2)
	for(var/list/w in todo)
		if(w.len > 6)
			od_drift(w[1], w[7][1], w[7][2])
		var/ticks = ph == "intap" || ph == "outtap" ? 40 : (ph == "indrift" ? 60 : 16)
		walk_mob(w[1], w[2], w[6], ticks, (ph == "intap" || ph == "outtap") ? "tap" : "hold", ph == "outdrift")
	wait_all()
	for(var/list/w in todo)
		walks++
		var/mob/w/M = w[1]
		var/still = w[3] <= 2
		if(ph == "inbump")
			check_bump(M, w[2], w[3], w[4], w[5])
		else if(ph == "in" || ph == "incard" || ph == "intap" || ph == "indiag" || ph == "indrift")
			check_in(M, w[2], w[3], w[4], w[5], ph == "intap", still, ph == "indrift")
		else
			check_out(M, w[2], w[3], w[4], w[5], ph == "outtap", ph == "outdrift")

/proc/regress_run()
	build()
	for(var/a in BOARD_ANGLES)
		var/before = fails.len
		for(var/ph in BOARD_PHASES)
			phase(a, ph)
		regress_log("angle [a]", "fails [fails.len - before]")
	for(var/f in fails)
		world.log << "BOARDFAIL [f]"
	world.log << "BOARD walks [walks] fails [fails.len] misses [misses]"
	regress_log("walks", "[walks > 0]")
