// tgmemory.py: times the od_memory procs in a running round and takes the player's admin rank away and gives it back.
// Lines start with "ODMEM ".
/datum/odround_extra/memory/run(client/C)
	C.holder?.deactivate()
	world.log << "ODMEM player rights=[check_rights_for(C, R_DEBUG) ? 1 : 0]"
	// The driver tries a verb as a player here
	sleep(50)
	C = GLOB.directory[C.ckey]
	var/datum/admins/rank = GLOB.deadmins[C.ckey]
	rank?.activate()
	world.log << "ODMEM admin rights=[check_rights_for(C, R_DEBUG) ? 1 : 0] log=[GLOB.log_directory]/memory.log"
	od_memory_mark("Round start")
	for(var/i in 1 to 5)
		var/list/light = od_memory_types(null, 100)
		var/mark_ms = od_memory_mark("test")
		var/list/growth = od_memory_growth("Round start")
		var/list/procs = od_sleeping_procs()
		var/list/sizes = od_memory_types(null, 100, 1)
		world.log << "ODMEM ms types=[light["ms"]] mark=[mark_ms] growth=[growth["ms"]] sleeping=[procs["ms"]] sizes=[sizes["ms"]]"
		sleep(5)
	od_memory_unmark("test")
	var/list/totals = od_memory_totals()
	var/list/types = od_memory_types(null, 1)
	world.log << "ODMEM sum types=[num2text(types["objects"], 12)] objects=[num2text(totals["objects"] + 1, 12)]"
	var/list/kinds = list()
	for(var/path in list(/turf, /mob, /area, /list))
		kinds += "[path]=[num2text(od_memory_types(path, 1)["objects"], 12)]"
	world.log << "ODMEM kinds [kinds.Join(" ")] turfs=[num2text(totals["turfs"], 12)] mobs=[totals["mobs"]] areas=[totals["areas"]] cells=[num2text(world.maxx * world.maxy * world.maxz, 12)]"
	world.log << "ODMEM report ms=[od_memory_report("[GLOB.log_directory]/memory_full.log", 1)]"
	winset(C, "mainwindow", "is-maximized=false;size=1500x900")
	world.log << "ODMEM ready"
