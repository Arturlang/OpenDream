// tgvision probe (MISC-60): SS14 vision, multi-z and the shuttle camera in a /tg/ round. With tground's round start,
// after the spawn. The driver writes "<id> <command> <args>" to odv_cmd.txt in the world folder; the probe logs
// "ODV ..." lines. Commands:
//   goto X Y Z        the player to that turf
//   openspace         the open space turf nearest the station's centre with a floor beside it: "ODV open X,Y,Z F X,Y"
//   window            a full-tile window beside a wall, and a floor 2 tiles out from it
//   launch            the mining shuttle flies (collide off) over clear space on its level
//   pose ANGLE        the flying shuttle at the clear area's centre at ANGLE, still
//   board             the player on a ship floor near the ship's middle
//   turn DEG          the flying shuttle turns DEG a second
//   where             the player's world place from the clear area's centre, its z, its Shuttle camera pick
//   quit

/datum/odround_extra/vision
	var/client/C
	var/mob/living/carbon/human/M
#ifdef OPENDREAM_SHUTTLES
	var/datum/od_ship/S
	var/obj/docking_port/mobile/port
	var/cx
	var/cy
#endif

/datum/odround_extra/vision/proc/log_line(text)
	world.log << "ODV [text]"

/datum/odround_extra/vision/run(client/C)
	src.C = C
	M = C.mob
	ADD_TRAIT(M, TRAIT_GODMODE, "tgvision")
	ADD_TRAIT(M, TRAIT_RESISTLOWPRESSURE, "tgvision")
	ADD_TRAIT(M, TRAIT_RESISTCOLD, "tgvision")
	ADD_TRAIT(M, TRAIT_NOBREATH, "tgvision")
	var/list/view = getviewsize(C.view)
	log_line("ready at=[M.x],[M.y],[M.z] view=[view[1]],[view[2]] maxz=[world.maxz]")
	var/last = ""
	while(TRUE)
		var/text = file2text("odv_cmd.txt")
		if(text && text != last)
			last = text
			var/list/parts = splittext(trim(text), " ")
			if(length(parts) >= 2)
				if(parts[2] == "quit")
					log_line("quit [parts[1]]")
					return
				try
					command(parts)
				catch(var/exception/e)
					log_line("done [parts[1]] error [e]")
		sleep(world.tick_lag)

/datum/odround_extra/vision/proc/command(list/parts)
	var/id = parts[1]
	switch(parts[2])
		if("goto")
			var/turf/T = locate(text2num(parts[3]), text2num(parts[4]), text2num(parts[5]))
			M.forceMove(T)
			log_line("done [id] at=[M.x],[M.y],[M.z]")
		if("openspace")
			find_open(id)
		if("window")
			find_window(id)
#ifdef OPENDREAM_SHUTTLES
		if("launch")
			launch(id)
		if("pose")
			S.grid.set_velocity(0, 0, 0)
			S.grid.place(cx, cy, text2num(parts[3]))
			log_line("done [id] angle=[S.grid.angle]")
		if("board")
			board(id)
		if("turn")
			S.grid.set_velocity(0, 0, text2num(parts[3]))
			log_line("done [id] turning")
		if("where")
			// The player's place in the world, from the clear area's centre on the host
			var/list/off = get_offset_world(locate(cx, cy, S.grid.host_z), M)
			log_line("done [id] where=[off ? "[round(off[1], 0.01)],[round(off[2], 0.01)]" : "none"] z=[M.z] cam=[od_shuttle_camera(C)]")
#endif
		else
			log_line("done [id] unknown [parts[2]]")

/// A full-tile window with a wall on one side, in a straight wall line, nearest the player: "ODV win X,Y W X,Y F X,Y"
/// (window, the wall beside it, a floor 2 tiles out from the window across the line)
/datum/odround_extra/vision/proc/find_window(id)
	var/best
	var/bestd = 1e9
	var/turf/bestw
	var/turf/bestf
	for(var/obj/structure/window/fulltile/W in range(30, M))
		var/turf/T = get_turf(W)
		for(var/dir in GLOB.cardinals)
			var/turf/closed/wall/wall = get_step(T, dir)
			if(!istype(wall))
				continue
			var/side = turn(dir, 90)
			for(var/out_dir in list(side, turn(side, 180)))
				var/turf/open/floor/F = get_step(get_step(T, out_dir), out_dir)
				if(!istype(F) || F.is_blocked_turf() || !istype(get_step(T, out_dir), /turf/open/floor))
					continue
				var/d = get_dist(M, T)
				if(d < bestd)
					bestd = d
					best = T
					bestw = wall
					bestf = F
	if(!best)
		log_line("done [id] win none")
		return
	var/turf/T = best
	log_line("done [id] win [T.x],[T.y] W [bestw.x],[bestw.y] F [bestf.x],[bestf.y],[bestf.z]")

/// Open space on a station level: the one nearest the level's centre with a plain floor beside it
/datum/odround_extra/vision/proc/find_open(id)
	var/best
	var/bestd = 1e9
	var/turf/bestf
	for(var/z in SSmapping.levels_by_trait(ZTRAIT_STATION))
		for(var/turf/open/openspace/O in block(locate(1, 1, z), locate(world.maxx, world.maxy, z)))
			var/d = abs(O.x - world.maxx / 2) + abs(O.y - world.maxy / 2)
			if(d >= bestd)
				continue
			for(var/dir in GLOB.cardinals)
				var/turf/open/floor/F = get_step(O, dir)
				if(istype(F) && !F.is_blocked_turf())
					best = O
					bestd = d
					bestf = F
					break
	if(!best)
		log_line("done [id] open none")
		return
	var/turf/O = best
	log_line("done [id] open [O.x],[O.y],[O.z] F [bestf.x],[bestf.y]")

#ifdef OPENDREAM_SHUTTLES
/datum/odround_extra/vision/proc/find_clear(z, half)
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

/datum/odround_extra/vision/proc/launch(id)
	if(!S?.flying)
		// The mining shuttle first; on maps where it cannot fly by hand, the first small shuttle that can
		var/list/ports = list()
		for(var/obj/docking_port/mobile/candidate as anything in SSshuttle.mobile_docking_ports)
			if(findtext(candidate.shuttle_id, "mining"))
				ports.Insert(1, candidate)
			else if(!findtext(candidate.shuttle_id, "emergency") && !findtext(candidate.shuttle_id, "arrival"))
				ports += candidate
		for(var/obj/docking_port/mobile/candidate as anything in ports)
			var/datum/od_ship/try_ship = candidate.get_od_ship()
			if(!try_ship)
				continue
			var/reason = try_ship.launch(M)
			var/until = world.time + 100
			while(world.time < until && !try_ship.flying)
				sleep(world.tick_lag)
			log_line("try [candidate.shuttle_id] flying=[try_ship.flying] ([reason])")
			if(try_ship.flying)
				port = candidate
				S = try_ship
				break
		if(!S?.flying)
			log_line("done [id] no shuttle flies")
			return
	S.grid.collide = FALSE
	if(!cx && !find_clear(S.grid.host_z, 16))
		log_line("done [id] no clear space")
		return
	log_line("done [id] flying ship_z=[S.grid.ship_z] host_z=[S.grid.host_z] area=[cx],[cy]")

/datum/odround_extra/vision/proc/board(id)
	var/turf/best
	var/bestd = 1e9
	var/mx = 0
	var/my = 0
	var/n = 0
	for(var/turf/T as anything in S.grid.turfs)
		mx += T.x
		my += T.y
		n++
	mx /= max(n, 1)
	my /= max(n, 1)
	for(var/turf/T as anything in S.grid.turfs)
		if(isspaceturf(T) || T.density || T.is_blocked_turf())
			continue
		var/d = abs(T.x - mx) + abs(T.y - my)
		if(d < bestd)
			bestd = d
			best = T
	if(!best)
		log_line("done [id] no floor")
		return
	M.forceMove(best)
	log_line("done [id] at=[M.x],[M.y],[M.z]")
#endif
