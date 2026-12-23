// Used by shiplight.py, which writes "<id> <command> <args>" to odv_cmd.txt in the world folder. Logs "ODV ..." lines.
//   lower             finds a mining shuttle docked on a deck that has another one above it
//   ships             lists every mobile port with its id, position and areas
//   board SHUTTLE     puts the player on a floor near the middle of the shuttle
//   beside SHUTTLE N  puts the player on the host, N tiles away from the hull
//   info SHUTTLE      shows the area types, light levels and light fixtures of the ship
//   launch SHUTTLE    launches it by hand without collisions
//   dock SHUTTLE      docks it by hand at the port it left from
//   tile SHUTTLE X Y  puts the player on a ship turf, counted from its southwest corner (0, 0)
//   out SHUTTLE X Y   puts the player on the host at that position
//   map SHUTTLE       prints the ship's turfs from north to south: # opaque, W window, . floor, D dense, space for none
//   vel X Y W / place X Y A / where   control the last launched ship
//   goto X Y Z        moves the player there, or to a floor next to space on level Z if X is 0
//   turf X Y Z        shows what's on that turf
//   quit

/datum/odround_extra/shiplight
	var/client/C
	var/mob/living/carbon/human/M
	var/datum/od_ship/S

/datum/odround_extra/shiplight/proc/log_line(text)
	world.log << "ODV [text]"

/datum/odround_extra/shiplight/run(client/C)
	src.C = C
	M = C.mob
	for(var/trait in list(TRAIT_GODMODE, TRAIT_RESISTLOWPRESSURE, TRAIT_RESISTCOLD, TRAIT_NOBREATH))
		ADD_TRAIT(M, trait, "shiplight")
	log_line("ready world=[world.maxx]x[world.maxy]x[world.maxz]")
	var/last = ""
	while(TRUE)
		var/text = file2text("odv_cmd.txt")
		if(text && text != last)
			last = text
			var/list/parts = splittext(trim(text), " ")
			if(length(parts) >= 2)
				if(parts[2] == "quit")
					log_line("done [parts[1]] quit")
					return
				try
					log_line("done [parts[1]] [command(parts)]")
				catch(var/exception/e)
					log_line("done [parts[1]] error [e] [e.file]:[e.line]")
		sleep(world.tick_lag)

/datum/odround_extra/shiplight/proc/port_of(id)
	for(var/obj/docking_port/mobile/P as anything in SSshuttle.mobile_docking_ports)
		if(P.shuttle_id == id)
			return P

/datum/odround_extra/shiplight/proc/command(list/parts)
	switch(parts[2])
		if("lower")
			for(var/obj/docking_port/mobile/P as anything in SSshuttle.mobile_docking_ports)
				if(findtext(P.shuttle_id, "mining") && GET_Z_PLANE_OFFSET(P.z))
					return P.shuttle_id
			return "none"
		if("ships")
			for(var/obj/docking_port/mobile/P as anything in SSshuttle.mobile_docking_ports)
				log_line("ship [P.shuttle_id] at [P.x],[P.y],[P.z] [P.width]x[P.height] dir [P.dir]")
			log_line("offsets [json_encode(SSmapping.z_level_to_plane_offset)] lowest [json_encode(SSmapping.z_level_to_lowest_plane_offset)]")
			return "ships"
		if("where")
			return "at [S.grid.x],[S.grid.y] angle [S.grid.angle] z [S.grid.ship_z] host [S.grid.host_z]"
		if("goto")
			var/turf/goal = locate(text2num(parts[3]), text2num(parts[4]), text2num(parts[5]))
			if(!goal)
				for(var/turf/open/openspace/hole in block(locate(20, 20, text2num(parts[5])), locate(world.maxx - 20, world.maxy - 20, text2num(parts[5]))))
					for(var/dir in GLOB.cardinals)
						var/turf/open/floor/beside = get_step(hole, dir)
						if(istype(beside) && !beside.is_blocked_turf())
							goal = beside
					if(goal)
						break
			if(!goal)
				return "no turf"
			M.forceMove(goal)
			return "at [M.x],[M.y],[M.z] [M.loc.type]"
		if("turf")
			var/turf/T = locate(text2num(parts[3]), text2num(parts[4]), text2num(parts[5]))
			var/list/things = list()
			for(var/atom/movable/thing as anything in T)
				things += "[thing.type][thing.opacity ? " OPAQUE" : ""] p[thing.plane]"
			return "[T.type] opacity [T.opacity] plane [T.plane] area [T.loc] lit [od_lumcount(T)] [things.Join(", ")]"
		if("vel")
			S.grid.set_velocity(text2num(parts[3]), text2num(parts[4]), text2num(parts[5]))
			return "vel"
		if("place")
			S.grid.place(text2num(parts[3]), text2num(parts[4]), text2num(parts[5]))
			return "at [S.grid.x],[S.grid.y] angle [S.grid.angle] ship z [S.grid.ship_z] host z [S.grid.host_z]"
	var/obj/docking_port/mobile/port = port_of(parts[3])
	if(!port)
		return "no shuttle"
	var/datum/od_ship/ship = port.get_od_ship()
	var/list/turfs = ship.ship_turfs()
	switch(parts[2])
		if("launch")
			S = ship
			var/reason = S.launch(M)
			var/until = world.time + 100
			while(world.time < until && !S.flying)
				sleep(world.tick_lag)
			if(S.flying)
				S.grid.collide = FALSE
			return "flying=[S.flying] ([reason]) z [S.grid?.ship_z] host [S.grid?.host_z] at [S.grid?.x],[S.grid?.y]"
		if("info")
			var/list/areas = list()
			var/lum = 0
			var/lit = 0
			var/lights = 0
			var/lights_on = 0
			var/sources = 0
			for(var/turf/T as anything in turfs)
				areas["[T.loc.type]"]++
				var/here = od_lumcount(T)
				lum += here
				if(here > 0.1)
					lit++
				for(var/obj/machinery/light/L in T)
					lights++
					if(L.on)
						lights_on++
					if(L.light)
						sources++
			return "turfs [length(turfs)] areas [json_encode(areas)] lum mean [round(lum / max(1, length(turfs)), 0.01)] lit [lit] fixtures [lights] on [lights_on] sources [sources]; player [M.x],[M.y],[M.z] area [get_area(M)]"
		if("dock")
			var/obj/docking_port/stationary/home = port.previous
			var/turf/at = get_turf(home)
			S.grid.place(S.grid.x, S.grid.y, 0)
			var/reason = S.dock_at(home, M)
			var/until = world.time + 100
			while(world.time < until && !S.held)
				sleep(world.tick_lag)
			return "held=[S.held] ([reason]) at [at?.x],[at?.y]"
		if("map", "tile", "out")
			var/left = world.maxx
			var/bottom = world.maxy
			var/right = 0
			var/top = 0
			var/z
			for(var/turf/T as anything in turfs)
				left = min(left, T.x)
				bottom = min(bottom, T.y)
				right = max(right, T.x)
				top = max(top, T.y)
				z = T.z
			if(parts[2] != "map")
				var/turf/place = locate(left + text2num(parts[4]), bottom + text2num(parts[5]), z)
				if(parts[2] == "out" && ship.on_grid())
					place = ship.grid.get_host_turf(place)
				M.forceMove(place)
				return "at [M.x],[M.y],[M.z] [M.loc.type]"
			for(var/y = top, y >= bottom, y--)
				var/row = ""
				for(var/x in left to right)
					var/turf/T = locate(x, y, z)
					var/mark = (T in turfs) ? (T.opacity ? "#" : T.density ? "D" : ".") : " "
					if(mark == ".")
						for(var/atom/movable/thing as anything in T)
							if(thing.opacity)
								mark = "#"
							else if(istype(thing, /obj/structure/window))
								mark = "W"
							else if(thing.density && mark == ".")
								mark = "D"
					row += mark
				log_line("map [row]|")
			return "box [left],[bottom] [right],[top] z [z]"
		if("board", "beside")
			var/mx = 0
			var/my = 0
			for(var/turf/T as anything in turfs)
				mx += T.x
				my += T.y
			mx /= length(turfs)
			my /= length(turfs)
			if(parts[2] == "beside")
				var/top = 0
				var/z = 0
				for(var/turf/T as anything in turfs)
					top = max(top, T.y)
					z = T.z
				var/turf/out = locate(round(mx), top + text2num(parts[4]), z)
				if(ship.on_grid())
					out = ship.grid.get_host_turf(out)
				M.forceMove(out)
				return "at [M.x],[M.y],[M.z] [M.loc.type]"
			var/turf/best
			var/bestd = 1e9
			for(var/turf/T as anything in turfs)
				if(isspaceturf(T) || T.density || T.is_blocked_turf())
					continue
				var/d = abs(T.x - mx) + abs(T.y - my)
				if(d < bestd)
					bestd = d
					best = T
			M.forceMove(best)
			return "at [M.x],[M.y],[M.z] [best.type]"
	return "unknown"
