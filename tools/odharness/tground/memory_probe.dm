// tgmemory.py: times the od_memory procs in a running round and takes the player's admin rank away and gives it back.
// Lines start with "ODMEM ".

// Initialized before GLOB, so it tracks nearly every list in the round
var/global/odmem_makers = islist(od_memory_list_makers("start"))

/proc/odmem_rows(title, list/result)
	world.log << "ODMEM [title] ms=[result["ms"]] lists=[num2text(result["lists"], 12)] items=[num2text(result["items"], 12)] mb=[round(result["kb"] / 1024)]"
	for(var/list/row in result["rows"])
		var/list/cells = list()
		for(var/column in row)
			cells += isnum(row[column]) ? num2text(round(row[column]), 12) : "[row[column]]"
		world.log << "ODMEM [title]: [cells.Join(" | ")]"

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
	for(var/i in 1 to 5)
		var/list/gc_before = od_memory()
		var/mark_ms = od_memory_mark("lists")
		var/mark_lists_ms = od_memory_mark("lists", 1)
		var/list/holders = od_memory_list_holders()
		var/list/growth = od_memory_list_holders(null, 50, "lists")
		var/list/makers = od_memory_list_makers()
		world.log << "ODMEM ms lists mark=[mark_ms] mark_lists=[mark_lists_ms] holders=[holders["ms"]] holders_growth=[growth["ms"]] makers=[makers["ms"]]"
		var/list/gc_after = od_memory()
		world.log << "ODMEM gc of those: gen0=[gc_after["gc0"] - gc_before["gc0"]] gen2=[gc_after["gc2"] - gc_before["gc2"]] pauses=[gc_after["gc_pause_ms"] - gc_before["gc_pause_ms"]] ms"
		sleep(5)
	odmem_rows("holders", od_memory_list_holders(null, 25))
	odmem_rows("holders datum", od_memory_list_holders("/datum", 10))
	odmem_rows("holders inside", od_memory_list_holders("inside", 10))
	odmem_rows("holders procs", od_memory_list_holders("/proc/", 10))
	odmem_rows("holders unknown", od_memory_list_holders("unknown", 1))
	odmem_rows("makers", od_memory_list_makers("get", null, 25))
	odmem_rows("makers before", od_memory_list_makers("get", "before the start", 1))
	odmem_rows("makers engine", od_memory_list_makers("get", "engine", 1))
	sleep(300)
	odmem_rows("holders growth", od_memory_list_holders(null, 10, "lists"))
	odmem_rows("makers growth", od_memory_list_makers("get", null, 10, "lists"))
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
