// tghall probe (tghall.py, LIGHT-73's look): the player stands in station hallways by their fire alarms. Commands as
// tglight_probe.dm (odl_cmd.txt, "ODL ..." lines):
//   alarms          "ODL alarm <x> <y> <z> <area>" for fire alarms of hallways, then "ODL alarms <id> <count>"
//   go X Y Z        the player to a turf: "ODL at <id>"
//   lights ON       the lights of the player's area on or off (1 / 0): "ODL lights <id> <count>"
//   quit

/datum/odround_extra/tghall
	var/mob/living/carbon/human/M

/datum/odround_extra/tghall/proc/log_line(text)
	world.log << "ODL [text]"

/datum/odround_extra/tghall/run(client/C)
	M = C.mob
	ADD_TRAIT(M, TRAIT_GODMODE, "tghall")
	log_line("ready map=[SSmapping.current_map.map_name]")
	var/last = ""
	while(TRUE)
		var/text = file2text("odl_cmd.txt")
		if(text && text != last)
			last = text
			var/list/parts = splittext(trim(text), " ")
			if(length(parts) >= 2)
				if(parts[2] == "quit")
					return
				command(parts)
		sleep(world.tick_lag)

/datum/odround_extra/tghall/proc/command(list/parts)
	var/id = parts[1]
	switch(parts[2])
		if("alarms")
			var/count = 0
			for(var/obj/machinery/firealarm/F as anything in SSmachines.get_machines_by_type_and_subtypes(/obj/machinery/firealarm))
				var/area/A = get_area(F)
				if(!istype(A, /area/station/hallway) && !istype(A, /area/station/engineering))
					continue
				count++
				log_line("alarm [F.x] [F.y] [F.z] [A.type]")
			log_line("alarms [id] [count]")
		if("go")
			M.forceMove(locate(text2num(parts[3]), text2num(parts[4]), text2num(parts[5])))
			log_line("at [id]")
		if("lights")
			var/area/A = get_area(M)
			var/count = 0
			for(var/obj/machinery/light/L as anything in SSmachines.get_machines_by_type_and_subtypes(/obj/machinery/light))
				if(get_area(L) != A)
					continue
				count++
				if(text2num(parts[3]))
					L.on = TRUE
					L.update(FALSE)
				else
					L.set_on(FALSE)
			log_line("lights [id] [count]")
