// tgboard probe (tgboard.py, SHUTTLE-12/23): boarding a flying /tg/ shuttle with a real client. With tground's round
// start, after the spawn. The mining shuttle flies (collide off) over a clear part of space on the station level with
// its airlock held open. tgboard.py drives it: it writes "<id> <command> <args>" to odb_cmd.txt in the world folder,
// the probe runs it and logs "ODB ..." lines; the keys and clicks come from the real client (probe keydown / mouse).
// Commands:
//   launch                  fly (again, after a dock), airlock open
//   pose ANGLE still|drift|turn   the ship at the area's centre at ANGLE, still, drifting or turning
//   case NAME TICKS         the player put where case NAME starts; "ODB ok" gives the keys; then a line per tick
//                           ("ODB tr") for TICKS ticks and "ODB end"
//   dock                    back at its dock with the player holding the hull; "ODB docked"
//   quit
#ifdef OPENDREAM_SHUTTLES

var/global/datum/odround_extra/board/odb_probe

/datum/odround_extra/board
	var/datum/od_ship/S
	var/obj/docking_port/mobile/port
	var/client/C
	var/mob/living/carbon/human/M
	var/turf/door
	var/out_dir
	var/cx
	var/cy
	var/zh
	var/home_x
	var/home_y
	var/home_angle
	var/motion = "still"
	/// The hull turf a hold case clicks
	var/turf/aim_wall
	/// The ship turf past the hull's corner, beside its last tile (hold: crawled to)
	var/turf/corner_turf

/datum/odround_extra/board/proc/log_line(text)
	world.log << "ODB [text]"

/datum/odround_extra/board/proc/dvec(d)
	return list(((d & EAST) ? 1 : 0) - ((d & WEST) ? 1 : 0), ((d & NORTH) ? 1 : 0) - ((d & SOUTH) ? 1 : 0))

/// Degrees counterclockwise from east
/datum/odround_extra/board/proc/dang(d)
	var/list/v = dvec(d)
	return arctan(v[1], v[2])

/datum/odround_extra/board/proc/adiff(a, b)
	var/d = a - b
	d -= round(d / 360) * 360
	if(d > 180)
		d -= 360
	return abs(d)

/// The dir of 8 nearest to angle a (counterclockwise from east)
/datum/odround_extra/board/proc/near_dir(a)
	var/best = EAST
	var/bd = 999
	for(var/d in GLOB.alldirs)
		var/x = adiff(dang(d), a)
		if(x < bd)
			bd = x
			best = d
	return best

/datum/odround_extra/board/proc/find_clear(z, half)
	for(var/y in 20 + half to world.maxy - 20 - half step 7)
		for(var/x in 20 + half to world.maxx - 20 - half step 7)
			var/clear = TRUE
			for(var/turf/T as anything in block(locate(x - half, y - half, z), locate(x + half, y + half, z)))
				if(!isspaceturf(T) || length(T.contents))
					clear = FALSE
					break
			if(clear)
				cx = x
				cy = y
				return TRUE
	return FALSE

/// A host turf a mob can float on beside the hull: space, nothing dense, not under the hull
/datum/odround_extra/board/proc/free_space(turf/H)
	if(!H || !isspaceturf(H) || H.density || H.z != zh)
		return FALSE
	for(var/atom/movable/A in H)
		if(A.density && A != M)
			return FALSE
	var/turf/over = S.grid.get_ship_turf(H)
	return !over || isspaceturf(over)

/// A ship floor a mob can stand on
/datum/odround_extra/board/proc/free_floor(turf/T)
	if(!T || isspaceturf(T) || T.density)
		return FALSE
	for(var/atom/movable/A in T)
		if(A.density && A != M)
			return FALSE
	return TRUE

/datum/odround_extra/board/run(client/C)
	src.C = C
	M = C.mob
	odb_probe = src
	ADD_TRAIT(M, TRAIT_GODMODE, "tgboard")
	ADD_TRAIT(M, TRAIT_RESISTLOWPRESSURE, "tgboard")
	ADD_TRAIT(M, TRAIT_RESISTCOLD, "tgboard")
	ADD_TRAIT(M, TRAIT_NOBREATH, "tgboard")
	// The cases walk in zero g by the engine (a player's pick, off by default)
	if(!__odround_zg_pick(C, TRUE))
		log_line("FAIL zero-g pixel movement pick not read by the server")
		return
	for(var/obj/docking_port/mobile/candidate as anything in SSshuttle.mobile_docking_ports)
		if(findtext(candidate.shuttle_id, "mining"))
			port = candidate
			break
	if(!port)
		log_line("FAIL no mining shuttle")
		return
	S = port.get_od_ship()
	if(!do_launch())
		return
	home_x = S.grid.x
	home_y = S.grid.y
	home_angle = S.grid.angle
	zh = S.grid.host_z
	if(!find_clear(zh, 16))
		log_line("FAIL no clear space on z [zh]")
		return
	var/list/view = getviewsize(C.view)
	log_line("ready area=[cx],[cy],[zh] door=[door.x],[door.y] out=[out_dir] ship_z=[S.grid.ship_z] view=[view[1]],[view[2]] walk_delay=[M.cached_multiplicative_slowdown] tick_lag=[world.tick_lag] home=[home_x],[home_y],[home_angle]")
	var/last = ""
	while(TRUE)
		var/text = file2text("odb_cmd.txt")
		if(text && text != last)
			last = text
			var/list/parts = splittext(trim(text), " ")
			if(length(parts) >= 2)
				if(parts[2] == "quit")
					log_line("quit [parts[1]]")
					return
				command(parts)
		sleep(world.tick_lag)

/datum/odround_extra/board/proc/do_launch()
	if(!S.flying)
		var/reason = S.launch(M)
		var/until = world.time + 150
		while(world.time < until && !S.flying)
			sleep(world.tick_lag)
		if(!S.flying)
			log_line("FAIL shuttle did not fly ([reason])")
			return FALSE
	S.grid.collide = FALSE
	door = null
	for(var/turf/T as anything in S.grid.turfs)
		var/obj/machinery/door/airlock/A = locate() in T
		if(!A)
			continue
		for(var/d in GLOB.cardinals)
			var/turf/O = get_step(T, d)
			if(O && isspaceturf(O))
				door = T
				out_dir = d
		A.autoclose = FALSE
		A.unbolt()
		INVOKE_ASYNC(A, TYPE_PROC_REF(/obj/machinery/door/airlock, open), BYPASS_DOOR_CHECKS)
	if(!door)
		log_line("FAIL no airlock on the hull edge")
		return FALSE
	sleep(15)
	var/obj/machinery/door/airlock/A = locate() in door
	log_line("launched door=[door.x],[door.y] out=[out_dir] open=[!A.density]")
	return TRUE

/datum/odround_extra/board/proc/command(list/parts)
	var/id = parts[1]
	switch(parts[2])
		if("launch")
			do_launch()
			log_line("done [id]")
		if("pose")
			motion = parts[4]
			pose(text2num(parts[3]))
			log_line("done [id] angle=[S.grid.angle]")
		if("case")
			start_case(id, parts[3], text2num(parts[4]))
		if("dock")
			dock_case(id)
		if("holdwhy")
			// After a hold click: why it held or not
			var/list/off = aim_wall ? get_offset_world(M, aim_wall) : null
			log_line("holdwhy [id] held=[(M in S.grid.attached) ? 1 : 0] z=[M.z] at=[M.x],[M.y] adjacent=[aim_wall?.Adjacent(M)] off=[off ? "[round(off[1], 0.01)],[round(off[2], 0.01)]" : "-"] near=[od_hull_near(M) ? 1 : 0] gravity=[M.has_gravity()] lying=[M.body_position] drift=[json_encode(od_drift_info(M))]")
		if("lightplanes")
			// A level in world.maxz that SSmapping does not know yet (as during add_new_zlevel): the light planes
			// must not index past SSmapping's lists
			world.maxz++
			var/ok = 1
			try
				SSlighting.od_set_light_planes()
			catch(var/exception/e)
				ok = 0
				log_line("lightplanes error [e]")
			log_line("lightplanes [id] ok=[ok] maxz=[world.maxz] known=[length(SSmapping.z_level_to_plane_offset)]")
		if("back")
			// The key back to the door from where the player is now (off the ship: the world's frame)
			log_line("back [id] k=[M.z != S.grid.ship_z ? get_dir(M, door) : 0]")
		if("crawl")
			// Tiles from the holder to the corner (it may hold on a tile beside the one it was put at)
			var/turf/T = get_turf(M)
			log_line("crawl [id] taps=[T && corner_turf && T.z == corner_turf.z ? get_dist(T, corner_turf) : -1] held=[(M in S.grid.attached) ? 1 : 0]")
		if("aim")
			// The hull turf nearest the player now (a moving ship moved since the case began; at a turned pose the
			// planned one can be out of reach), as a player clicks the hull beside them
			var/turf/near = nearest_hull()
			if(near)
				aim_wall = near
			var/list/off = aim_wall ? get_offset_world(M, aim_wall) : null
			log_line("aim [id] click=[off ? "[round(off[1], 0.001)],[round(off[2], 0.001)]" : "none"]")
		else
			log_line("done [id] unknown [parts[2]]")

/datum/odround_extra/board/proc/pose(angle)
	S.grid.set_velocity(0, 0, 0)
	S.grid.place(cx, cy, angle)
	switch(motion)
		if("drift")
			S.grid.set_velocity(0.45, 0.25, 0)
		if("turn")
			S.grid.set_velocity(0, 0, 15)

/datum/odround_extra/board/proc/reset_mob()
	S.grid.detach(M)
	QDEL_NULL(M.drift_handler)
	if(od_drift_info(M))
		od_drift(M, 0, 0)
	M.od_zg_key = M.od_zg_dir = 0
	M.SetAllImmobility(0)
	M.set_resting(FALSE, silent = TRUE)
	M.stop_pulling()

/// Where the ship's turf T is in the world (tiles), from the host turf under the door
/datum/odround_extra/board/proc/world_of(turf/T)
	var/turf/dh = S.grid.get_host_turf(door)
	var/list/off = get_offset_world(dh, T)
	return list(dh.x + off[1], dh.y + off[2])

/// Velocity of the hull at world place p (tiles a second)
/datum/odround_extra/board/proc/hull_vel(list/p)
	var/w = S.grid.angular_velocity * PI / 180
	return list(S.grid.vel_x - w * (p[2] - S.grid.y), S.grid.vel_y + w * (p[1] - S.grid.x))

/// Outside: the host turf and world key (straight or diagonal) whose step lands on the door, the key nearest the way in
/datum/odround_extra/board/proc/outside_start(diag)
	var/turf/dh = S.grid.get_host_turf(door)
	var/want = dang(turn(out_dir, 180)) + S.grid.angle
	var/best_score = 1e9
	var/list/best
	for(var/turf/H in range(2, dh))
		if(!free_space(H))
			continue
		for(var/k in (diag ? GLOB.diagonals : GLOB.cardinals))
			if(get_step_world(H, k) != door)
				continue
			var/score = adiff(dang(k), want) * 10 + get_dist(H, dh)
			if(score < best_score)
				best_score = score
				best = list(H, k)
	return best

/datum/odround_extra/board/proc/start_case(id, name, ticks)
	reset_mob()
	var/in_dir = turn(out_dir, 180)
	var/world_in = near_dir(dang(in_dir) + S.grid.angle)
	var/turf/start
	var/k1 = 0
	var/k2 = 0
	var/extra = ""
	var/fvx = 0
	var/fvy = 0
	switch(name)
		if("in_held", "in_tap", "in_diag", "in_letgo", "in_drop")
			var/list/got = outside_start(name == "in_diag" || name == "in_drop")
			if(!got)
				log_line("ok [id] none why=no_outside_spot")
				return
			start = got[1]
			k1 = got[2]
			k2 = in_dir
			if(name == "in_drop") // The straight key nearest the way in, of the two that are down
				var/want = dang(in_dir) + S.grid.angle
				k2 = adiff(dang(k1 & (NORTH|SOUTH)), want) < adiff(dang(k1 & (EAST|WEST)), want) ? k1 & (NORTH|SOUTH) : k1 & (EAST|WEST)
		if("out_held")
			start = get_step(door, in_dir)
			if(free_floor(get_step(start, in_dir)))
				start = get_step(start, in_dir)
			k1 = out_dir
		if("out_diag")
			for(var/side in list(turn(out_dir, 90), turn(out_dir, -90)))
				var/turf/T = get_step(door, turn(out_dir | side, 180))
				if(free_floor(T))
					start = T
					k1 = out_dir | side
					break
		if("step_off")
			start = door
			k1 = out_dir
			k2 = near_dir(dang(in_dir) + S.grid.angle)
		if("float_in")
			// 3 tiles out, floating at the door at 1.5 tiles a second (the door's own motion added and led)
			var/list/dw = world_of(door)
			var/wa = dang(out_dir) + S.grid.angle
			var/turf/H = locate(round(dw[1] + 3 * cos(wa) + 0.5), round(dw[2] + 3 * sin(wa) + 0.5), zh)
			if(!free_space(H))
				log_line("ok [id] none why=no_float_spot")
				return
			start = H
			var/w = S.grid.angular_velocity * PI / 180
			var/t = 2
			var/list/aim = dw
			for(var/i in 1 to 4)
				var/rx = dw[1] - S.grid.x
				var/ry = dw[2] - S.grid.y
				var/c = cos(w * t * 180 / PI)
				var/s = sin(w * t * 180 / PI)
				aim = list(S.grid.x + rx * c - ry * s + S.grid.vel_x * t, S.grid.y + rx * s + ry * c + S.grid.vel_y * t)
				t = sqrt((aim[1] - H.x) ** 2 + (aim[2] - H.y) ** 2) / 1.5
			var/list/hv = hull_vel(dw)
			var/vx = (aim[1] - H.x) / t
			var/vy = (aim[2] - H.y) / t
			k1 = near_dir(arctan(vx - hv[1], vy - hv[2]))
			fvx = vx
			fvy = vy
			extra = " vel=[round(vx, 0.01)],[round(vy, 0.01)]"
		if("hold", "hold_board")
			// Beside the hull on the door's side: hold crawls past the corner and lets go; hold_board boards
			var/turf/O0 = get_step(door, out_dir)
			var/p = turn(out_dir, 90)
			var/K = 0
			for(var/k in 1 to 12)
				var/turf/O = O0
				for(var/j in 1 to k)
					O = get_step(O, p)
				var/turf/inner = get_step(O, in_dir)
				if(!inner || isspaceturf(inner))
					K = k
					break
			if(!K)
				log_line("ok [id] none why=no_corner")
				return
			// hold: two tiles before the corner; hold_board: in front of the door, holding the wall beside it
			var/at = name == "hold" ? max(1, K - 2) : 0
			var/turf/O = O0
			for(var/j in 1 to at)
				O = get_step(O, p)
			var/turf/H = S.grid.get_host_turf(O)
			var/turf/wall = get_step(O, name == "hold" ? in_dir : in_dir | p)
			if(!free_space(H))
				log_line("ok [id] none why=no_hold_spot")
				return
			start = H
			k1 = name == "hold" ? p : in_dir
			k2 = in_dir
			M.forceMove(H)
			aim_wall = wall
			corner_turf = O0
			for(var/j in 1 to K)
				corner_turf = get_step(corner_turf, p)
			var/list/off = get_offset_world(M, wall)
			extra = " click=[round(off[1], 0.001)],[round(off[2], 0.001)] corner=[K - at] away=[out_dir]"
	if(!start)
		log_line("ok [id] none why=no_start")
		return
	M.forceMove(start)
	M.setDir(start.z == zh ? world_in : in_dir)
	// Beside a moving ship the player floats with it (it let go of the hull there), so the door stays in line
	var/comoving = 0
	if(motion != "still" && (name == "in_held" || name == "in_diag" || name == "in_tap") && od_auto_hold(M, S))
		// A tick on the hull first: a hold and a let go in one tick were drawn at the hold's place
		sleep(world.tick_lag * 2)
		S.grid.detach(M)
		comoving = 1
		M.setDir(world_in)
	extra += " comoving=[comoving]"
	if(name == "out_held" || name == "out_diag" || name == "step_off")
		M.setDir(k1)
	if(name == "float_in")
		// The handler first: it gives the engine its own speed (none), then the float's velocity
		new /datum/drift_handler/od_carry(M, od_vector_angle(fvx, fvy), TRUE)
		od_drift(M, fvx, fvy)
	log_line("ok [id] [name] k1=[k1] k2=[k2] in=[in_dir] out=[out_dir] world_in=[world_in] start=[start.x],[start.y],[start.z == zh ? "h" : "s"] angle=[round(S.grid.angle, 0.1)][extra]")
	spawn(0)
		trace(id, ticks)

/// The hull turf (not the door) nearest the player on the station level, within a tile, or null
/datum/odround_extra/board/proc/nearest_hull()
	var/turf/H = get_turf(M)
	if(!H || H.z != zh)
		return null
	var/turf/best
	var/bd = 99
	for(var/turf/R in block(locate(H.x - 1, H.y - 1, zh), locate(H.x + 1, H.y + 1, zh)))
		var/turf/hull = S.grid.get_ship_turf(R)
		if(!hull || isspaceturf(hull) || hull == door)
			continue
		var/list/o = get_offset_world(M, hull)
		var/d = o[1] ** 2 + o[2] ** 2
		if(d < bd)
			bd = d
			best = hull
	return best

/datum/odround_extra/board/proc/tile_kind(turf/T)
	if(!T)
		return "none"
	if(isspaceturf(T))
		return "space"
	return T.density ? "wall" : "floor"

/// A level change of the player: who moved it (the proc chain), for the trace
/datum/odround_extra/board/proc/on_moved(datum/source, atom/old_loc)
	SIGNAL_HANDLER
	if(old_loc?.z == M.z)
		return
	var/chain = ""
	var/callee/c = caller
	for(var/n in 1 to 12)
		if(!c)
			break
		chain += " [c.proc]"
		c = c.caller
	log_line("mv [world.time] [old_loc?.x],[old_loc?.y],[old_loc?.z] -> [M.x],[M.y],[M.z]:[chain]")

/datum/odround_extra/board/proc/trace(id, ticks)
	RegisterSignal(M, COMSIG_MOVABLE_MOVED, PROC_REF(on_moved), override = TRUE)
	for(var/i in 1 to ticks)
		var/turf/T = get_turf(M)
		var/on = T?.z == S.grid.ship_z
		var/turf/H = on ? S.grid.get_host_turf(T) : T
		var/list/info = od_drift_info(M)
		var/o = info ? "[round(info[3], 0.01)],[round(info[4], 0.01)]" : "-"
		var/v = info ? "[round(info[1], 0.01)],[round(info[2], 0.01)]" : "-"
		var/held = (M in S.grid.attached) ? 1 : 0
		log_line("tr [id] [i] [world.time] on=[on] t=[T?.x],[T?.y] h=[H?.x],[H?.y] wd=[od_frame_dir(M.dir, M.z, zh)] d=[M.dir] att=[held] k=[C?.intended_direction] dr=[M.drift_handler ? 1 : 0] o=[o] v=[v] tt=[tile_kind(T)] a=[round(S.grid.angle, 0.1)]")
		sleep(world.tick_lag)
	var/turf/T = get_turf(M)
	var/on = T?.z == S.grid.ship_z
	var/turf/H = on ? S.grid.get_host_turf(T) : T
	var/turf/over = on ? null : S.grid.get_ship_turf(H)
	log_line("end [id] on=[on] t=[T?.x],[T?.y] tt=[tile_kind(T)] under_hull=[over && !isspaceturf(over) ? 1 : 0] att=[(M in S.grid.attached) ? 1 : 0] dr=[M.drift_handler ? 1 : 0] dist_door=[on ? get_dist(T, door) : -1] knocked=[M.body_position == LYING_DOWN ? 1 : 0]")

/// The ship back over its dock, the player holding the hull, then a dock
/datum/odround_extra/board/proc/dock_case(id)
	reset_mob()
	var/obj/docking_port/stationary/home = port.previous
	S.grid.set_velocity(0, 0, 0)
	S.grid.place(home_x, home_y, home_angle)
	sleep(2)
	var/turf/spot
	var/turf/home_turf = locate(round(home_x), round(home_y), zh)
	for(var/turf/T as anything in RANGE_TURFS(8, home_turf))
		if(!isspaceturf(T) || T.density)
			continue
		M.forceMove(T)
		if(od_hull_near(M) && od_auto_hold(M, S))
			spot = T
			break
	if(!spot || !home)
		log_line("docked [id] none why=no_spot")
		return
	var/held = M.z == S.grid.ship_z
	var/reason = S.dock_at(home, M)
	var/until = world.time + 60
	while(world.time < until && S.flying)
		sleep(world.tick_lag)
	var/turf/at = get_turf(M)
	log_line("docked [id] reason=[reason || "ok"] held_on_ship=[held] docked=[!S.flying] on_station=[M.z == zh] tt=[tile_kind(at)] place=[at?.x],[at?.y] from=[spot.x],[spot.y]")

#endif
