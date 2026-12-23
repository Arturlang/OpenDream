// A tg copy that loads every station on shared levels (branch od-all-stations): tground.py --extra
// allstations_probe.dm. The player is thrown through open space from one station's cell into the next and must
// arrive on the same level, with the next station in view. Lines "ODALL ...".

/datum/odround_extra/allstations/run(client/C)
	var/mob/living/player = C?.mob
	var/cell_width = SSmapping.station_cell_width
	var/cell_height = SSmapping.station_cell_height
	var/level = SSmapping.station_start
	world.log << "ODALL world [world.maxx]x[world.maxy]x[world.maxz] cell [cell_width]x[cell_height] station levels [level]..[level + SSmapping.station_depth - 1] stations [length(SSmapping.station_cell_areas)]"
	if(!istype(player) || !cell_width)
		world.log << "ODALL FAIL no living player or no station grid"
		return

	// A row of open space across the seam of the first two cells
	var/row = 0
	// Away from the level edge: there a mob is carried to the far side of the world
	for(var/y in 20 to cell_height - 20)
		var/clear = TRUE
		for(var/x in cell_width - 12 to cell_width + 13)
			var/turf/there = locate(x, y, level)
			if(!isspaceturf(there) || there.is_blocked_turf())
				clear = FALSE
				break
		if(clear)
			row = y
			break
	if(!row)
		world.log << "ODALL FAIL no clear row of space over the seam"
		return

	var/turf/start = locate(cell_width - 10, row, level)
	var/turf/goal = locate(cell_width + 11, row, level)
	player.forceMove(start)
	sleep(1 SECONDS)
	world.log << "ODALL start [player.x],[player.y],[player.z] area [get_area(player)] goal [goal.x],[goal.y],[goal.z]"
	player.throw_at(goal, 30, 2, spin = FALSE)
	var/crossed_at = 0
	for(var/tick in 1 to 100)
		sleep(1)
		if(!crossed_at && player.x > cell_width)
			crossed_at = tick
		if(player.x >= goal.x)
			break
	var/list/seen = list()
	for(var/turf/near in view(7, player))
		seen[near.type] = TRUE
	var/passed = player.z == level && player.x > cell_width
	world.log << "ODALL end [player.x],[player.y],[player.z] crossed after [crossed_at] ds, [length(view(7, player))] atoms in view, [length(seen)] turf types, client eye [C.eye == player ? "on the player" : "[C.eye]"]"

	// Then a jump to the middle of each station: one game, one level
	var/cell = 0
	for(var/list/cell_areas as anything in SSmapping.station_cell_areas)
		var/column = cell % 3
		var/line = round(cell / 3)
		cell++
		var/turf/middle = locate(column * cell_width + round(cell_width / 2), line * cell_height + round(cell_height / 2), level)
		player.forceMove(middle)
		sleep(5)
		world.log << "ODALL cell [cell] at [middle.x],[middle.y],[middle.z]: area [get_area(middle)], [length(cell_areas)] own areas, player there [player.loc == middle]"
	world.log << "ODALL [passed ? "PASS" : "FAIL"] travel through space from cell 1 to cell 2 on level [level]"

	// Time for shuttles that move by themselves to try their docks
	sleep(60 SECONDS)
	for(var/obj/docking_port/mobile/ship as anything in SSshuttle.mobile_docking_ports)
		var/obj/docking_port/stationary/at = ship.get_docked()
		world.log << "ODALL ship [ship.shuttle_id] ([ship.type]) at [ship.x],[ship.y],[ship.z] docked [at ? at.shuttle_id : "nowhere"]"
	world.log << "ODALL dock failures [GLOB.odall_dock_failures]"

GLOBAL_VAR_INIT(odall_dock_failures, 0)

/obj/docking_port/mobile/check_dock(obj/docking_port/stationary/S, silent = FALSE)
	. = ..()
	if(. || silent)
		return
	var/status = canDock(S)
	if(status == SHUTTLE_ALREADY_DOCKED)
		return
	GLOB.odall_dock_failures++
	world.log << "ODALL dockfail [shuttle_id] ([type]) at [x],[y],[z] to [S?.shuttle_id] at [S?.x],[S?.y],[S?.z]: [status]"
