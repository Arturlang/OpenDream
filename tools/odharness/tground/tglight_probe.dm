// tglight probe (tglight.py, MISC-61): engine light of the mining shuttle at a launch. With tground's round start,
// after the spawn. The player stands on the station beside the docked mining shuttle. tglight.py writes
// "<id> <command> <args>" to odl_cmd.txt in the world folder; the probe logs "ODL ..." lines. Commands:
//   launch          undock (od_ship launch), "ODL launched <id>"
//   away DX DY      the flying ship jumps DX, DY tiles and stops
//   lum             od_lumcount summed over the host turfs the docked ship covered: "ODL lum <id> sum=.. lit=.."
//   quit
#ifdef OPENDREAM_SHUTTLES

/datum/odround_extra/tglight
	var/datum/od_ship/S
	var/mob/living/carbon/human/M
	var/list/box

/datum/odround_extra/tglight/proc/log_line(text)
	world.log << "ODL [text]"

/datum/odround_extra/tglight/run(client/C)
	M = C.mob
	ADD_TRAIT(M, TRAIT_GODMODE, "tglight")
	var/obj/docking_port/mobile/port
	for(var/obj/docking_port/mobile/candidate as anything in SSshuttle.mobile_docking_ports)
		if(findtext(candidate.shuttle_id, "mining"))
			port = candidate
			break
	if(!port)
		log_line("FAIL no mining shuttle")
		return
	S = port.get_od_ship()
	var/list/ship = S.ship_turfs()
	var/x1 = 1e6
	var/y1 = 1e6
	var/x2 = -1e6
	var/y2 = -1e6
	for(var/turf/T as anything in ship)
		x1 = min(x1, T.x)
		y1 = min(y1, T.y)
		x2 = max(x2, T.x)
		y2 = max(y2, T.y)
	var/z = port.z
	box = list(x1, y1, x2, y2, z)
	// A station floor beside the ship, nearest its middle
	var/cx = (x1 + x2) / 2
	var/cy = (y1 + y2) / 2
	var/turf/best
	var/best_d = 1e6
	for(var/turf/T as anything in block(locate(x1 - 4, y1 - 4, z), locate(x2 + 4, y2 + 4, z)))
		if(T in ship)
			continue
		if(isspaceturf(T) || T.density || T.x >= x1 && T.x <= x2 && T.y >= y1 && T.y <= y2)
			continue
		var/blocked = FALSE
		for(var/atom/movable/A in T)
			if(A.density)
				blocked = TRUE
				break
		if(blocked)
			continue
		var/d = abs(T.x - cx) + abs(T.y - cy)
		if(d < best_d)
			best_d = d
			best = T
	if(!best)
		log_line("FAIL no floor beside the ship")
		return
	M.forceMove(best)
	log_line("ready box=[x1],[y1],[x2],[y2],[z] at=[best.x],[best.y] port=[port.x],[port.y]")
	var/last = ""
	while(TRUE)
		var/text = file2text("odl_cmd.txt")
		if(text && text != last)
			last = text
			var/list/parts = splittext(trim(text), " ")
			if(length(parts) >= 2)
				if(parts[2] == "quit")
					log_line("quit [parts[1]]")
					return
				command(parts)
		sleep(world.tick_lag)

/datum/odround_extra/tglight/proc/command(list/parts)
	var/id = parts[1]
	switch(parts[2])
		if("launch")
			var/reason = S.launch(M)
			var/until = world.time + 150
			while(world.time < until && !S.flying)
				sleep(world.tick_lag)
			S.grid.collide = FALSE
			log_line("launched [id] flying=[S.flying] reason=[reason]")
		if("board")
			// The player onto a free ship floor nearest the ship's middle
			var/turf/best
			var/best_d = 1e6
			var/cx = (box[1] + box[3]) / 2
			var/cy = (box[2] + box[4]) / 2
			for(var/turf/T as anything in S.ship_turfs())
				if(isspaceturf(T) || T.density)
					continue
				var/blocked = FALSE
				for(var/atom/movable/A in T)
					if(A.density)
						blocked = TRUE
						break
				if(blocked)
					continue
				var/d = abs(T.x - cx) + abs(T.y - cy)
				if(d < best_d)
					best_d = d
					best = T
			if(best)
				M.forceMove(best)
			log_line("boarded [id] at=[M.x],[M.y],[M.z]")
		if("drift")
			S.grid.set_velocity(text2num(parts[3]), text2num(parts[4]), 0)
			log_line("drifting [id]")
		if("away")
			S.grid.set_velocity(0, 0, 0)
			S.grid.place(S.grid.x + text2num(parts[3]), S.grid.y + text2num(parts[4]), S.grid.angle)
			log_line("moved [id] at=[S.grid.x],[S.grid.y]")
		if("lum")
			var/sum = 0
			var/lit = 0
			for(var/turf/T as anything in block(locate(box[1], box[2], box[5]), locate(box[3], box[4], box[5])))
				var/l = od_lumcount(T)
				sum += l
				if(l > 0.05)
					lit++
			log_line("lum [id] sum=[round(sum, 0.01)] lit=[lit]")
		else
			log_line("done [id] unknown [parts[2]]")

#endif
