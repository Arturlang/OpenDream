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
	var/obj/docking_port/mobile/port
	/// The ship's airlock to the dock, the ship turf inside it, the turf outside it (exit / enter)
	var/turf/door_in
	var/turf/door
	var/turf/door_out
	/// The ship's pose just after launch (x, y, angle), for redock
	var/list/home

/datum/odround_extra/tglight/proc/log_line(text)
	world.log << "ODL [text]"

/datum/odround_extra/tglight/run(client/C)
	M = C.mob
	ADD_TRAIT(M, TRAIT_GODMODE, "tglight")
	if(!use("mining"))
		log_line("FAIL no mining shuttle")
		return
	var/list/ship = S.ship_turfs()
	var/x1 = box[1]
	var/y1 = box[2]
	var/x2 = box[3]
	var/y2 = box[4]
	var/z = box[5]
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

/// Picks the mobile port whose shuttle_id is name (else the first that has it in its id); the box round its turfs
/datum/odround_extra/tglight/proc/use(name)
	var/obj/docking_port/mobile/found
	for(var/obj/docking_port/mobile/candidate as anything in SSshuttle.mobile_docking_ports)
		if(candidate.shuttle_id == name)
			found = candidate
			break
		if(!found && findtext(candidate.shuttle_id, name))
			found = candidate
	if(!found)
		return FALSE
	port = found
	S = port.get_od_ship()
	var/x1 = 1e6
	var/y1 = 1e6
	var/x2 = -1e6
	var/y2 = -1e6
	for(var/turf/T as anything in S.ship_turfs())
		x1 = min(x1, T.x)
		y1 = min(y1, T.y)
		x2 = max(x2, T.x)
		y2 = max(y2, T.y)
	box = list(x1, y1, x2, y2, port.z)
	return TRUE

/// The ship's airlock that opens onto a floor that is not the ship's (the dock), the turf inside and outside it
/datum/odround_extra/tglight/proc/find_door()
	door = door_in = door_out = null
	var/list/ship = S.ship_turfs()
	for(var/turf/T as anything in ship)
		var/obj/machinery/door/airlock/A = locate() in T
		if(!A)
			continue
		for(var/d in GLOB.cardinals)
			var/turf/O = get_step(T, d)
			var/turf/I = get_step(T, REVERSE_DIR(d))
			if(O && I && !(O in ship) && !isspaceturf(O) && !O.density && (I in ship) && !I.density)
				door = T
				door_out = O
				door_in = I
				A.autoclose = FALSE
				A.unbolt()
				INVOKE_ASYNC(A, TYPE_PROC_REF(/obj/machinery/door/airlock, open), BYPASS_DOOR_CHECKS)
				return TRUE
	return FALSE

/// Each lit atom on the ship's turfs and 3 turfs round them, contents 3 levels deep: "ODL kind <id> ..." lines
/datum/odround_extra/tglight/proc/list_kinds(id)
	var/list/turfs = list()
	for(var/turf/T as anything in S.ship_turfs())
		for(var/turf/N as anything in RANGE_TURFS(3, T))
			turfs[N] = TRUE
	var/n = 0
	for(var/turf/T as anything in turfs)
		var/list/atoms = list(T)
		var/list/next = T.contents.Copy()
		for(var/depth in 1 to 3)
			var/list/deeper = list()
			for(var/atom/movable/A as anything in next)
				atoms += A
				deeper += A.contents
			next = deeper
		for(var/atom/A as anything in atoms)
			if(!A.light_on || !A.light_range || !A.light_power)
				continue
			n++
			var/turf/at = get_turf(A)
			log_line("kind [id] sys=[A.light_system] type=[A.type] at=[at.x],[at.y],[at.z] loc=[A.loc?.type] ship=[(at in S.ship_turfs()) ? 1 : 0] range=[A.light_range]")
	log_line("kinds [id] n=[n]")

/// Walks the player along turfs, a step each 4 ticks, as a player who holds a key (glides)
/datum/odround_extra/tglight/proc/walk_turfs(list/turfs)
	for(var/turf/T as anything in turfs)
		var/until = world.time + 20
		while(world.time < until && get_turf(M) != T)
			M.Move(T, get_dir(M, T))
			sleep(world.tick_lag)
		sleep(4)

/datum/odround_extra/tglight/proc/command(list/parts)
	var/id = parts[1]
	switch(parts[2])
		if("kinds")
			list_kinds(id)
		if("flashlight")
			// A lit flashlight in the player's hand (an overlay light held by a mob)
			var/obj/item/flashlight/F = new(get_turf(M))
			M.put_in_hands(F)
			F.toggle_light()
			log_line("flashlight [id] on=[F.light_on] held=[F.loc == M]")
		if("use")
			log_line("using [id] ok=[use(parts[3])] id=[port?.shuttle_id] box=[json_encode(box)] docked=[port?.get_docked()?.shuttle_id]")
		if("docks")
			var/list/ids = list()
			for(var/obj/docking_port/stationary/D as anything in SSshuttle.stationary_docking_ports)
				if(port.canDock(D) == SHUTTLE_CAN_DOCK && !istype(D, /obj/docking_port/stationary/transit))
					ids += "[D.shuttle_id]@[D.z]"
			log_line("docks [id] [ids.Join(",")]")
		if("jump")
			// A console jump: tg's timed request, transit, arrival. A line per mode change, then "arrived"
			var/rc = SSshuttle.moveShuttle(port.shuttle_id, parts[3], TRUE)
			log_line("jumping [id] rc=[rc] t=[world.time]")
			var/mode = port.mode
			var/until = world.time + 1200
			while(world.time < until)
				if(port.mode != mode)
					mode = port.mode
					log_line("mode [id] [mode] t=[world.time] z=[port.z] mob_z=[M.z]")
				if(mode == SHUTTLE_IDLE && port.get_docked()?.shuttle_id == parts[3])
					break
				sleep(world.tick_lag)
			use(port.shuttle_id)
			log_line("arrived [id] ok=[port.get_docked()?.shuttle_id == parts[3]] t=[world.time] box=[json_encode(box)] mob=[M.x],[M.y],[M.z]")
		if("exit")
			var/found = find_door()
			log_line("door [id] found=[found] [door ? "[door.x],[door.y],[door.z]" : ""]")
			if(found)
				M.forceMove(door_in)
				sleep(10)
				log_line("walking [id] t=[world.time]")
				walk_turfs(list(door, door_out, get_step(door_out, get_dir(door, door_out))))
			log_line("exited [id] at=[M.x],[M.y],[M.z] t=[world.time]")
		if("enter")
			if(door)
				log_line("walking [id] t=[world.time]")
				walk_turfs(list(door_out, door, door_in))
			log_line("entered [id] at=[M.x],[M.y],[M.z] t=[world.time]")
		if("launch")
			var/reason = S.launch(M)
			var/until = world.time + 150
			while(world.time < until && !S.flying)
				sleep(world.tick_lag)
			S.grid.collide = FALSE
			home = list(S.grid.x, S.grid.y, S.grid.angle)
			log_line("launched [id] flying=[S.flying] reason=[reason]")
		if("redock")
			// Back at the launch pose, then a hand dock at the port it left (covered host turfs go to the ship level)
			S.grid.set_velocity(0, 0, 0)
			S.grid.place(home[1], home[2], home[3])
			sleep(2)
			var/reason = S.dock_at(port.previous, M)
			var/until = world.time + 80
			while(world.time < until && S.flying)
				sleep(world.tick_lag)
			sleep(10)
			log_line("redocked [id] reason=[reason || "ok"] docked=[!S.flying] at=[port.get_docked()?.shuttle_id]")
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
