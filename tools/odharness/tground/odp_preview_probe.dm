// TG-52 probe: the look of the map's computer consoles, in world.log lines "ODPREV ...". With no CBT a console takes
// map_previews.dmi (MAP_SWITCH) and its screen and keyboard states are not in it: the "" ERROR state is drawn.
var/global/__odprev_started = __odprev_start()

/proc/__odprev_start()
	spawn(0)
		while(!SSticker || SSticker.current_state < GAME_STATE_PREGAME)
			sleep(5)
		__odprev_run()
	return 1

/proc/__odprev_run()
	var/count = 0
	var/missing = 0
	for(var/obj/machinery/computer/C in world)
		count++
		var/list/parts = list()
		var/bad = !icon_exists(C.icon, C.icon_state)
		for(var/i in 1 to C.overlays.len)
			var/image/ov = C.overlays[i]
			var/ovicon = ov.icon || C.icon
			var/ok = icon_exists(ovicon, ov.icon_state)
			if(!ok)
				bad = TRUE
			parts += "[ov.icon_state][ok ? "" : "(MISSING)"]"
		if(bad)
			missing++
		if(count <= 3 || (bad && missing <= 3))
			world.log << "ODPREV [C.type] icon=[C.icon] state=[C.icon_state] overlays=[jointext(parts, ",")]"
	world.log << "ODPREV consoles=[count] with_missing_states=[missing]"
