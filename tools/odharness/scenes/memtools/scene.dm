// Client case memtools: od_memory_tools.dm (the file games copy) with the smallest adapter there is. The engine's
// numbers are checked here ("MEMTOOLS name=value" lines), the windows from the client.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/obj/leaky
	var/list/leaked

var/global/scene_admin = 1
var/global/list/scene_leaks = list()

/datum/od_memory_tools/allowed(client/user)
	return scene_admin

/datum/od_memory_tools/log_path()
	return "memtools_out.log"

/mob/verb/memory_stats()
	od_memory_tools.show_stats(client)

/mob/verb/memory_by_type()
	od_memory_tools.show_types(client)

/mob/verb/mark_memory()
	od_memory_tools.mark(client)

/mob/verb/memory_growth()
	od_memory_tools.show_growth(client)

/mob/verb/list_holders()
	od_memory_tools.show_list_holders(client)

/mob/verb/list_makers()
	od_memory_tools.show_list_makers(client)

/mob/verb/proc_times()
	od_memory_tools.show_proc_times(client)

/mob/verb/client_traffic()
	od_memory_tools.show_clients(client)

/mob/verb/leak()
	for(var/i in 1 to 25)
		var/obj/leaky/L = new(loc)
		L.leaked = list(1, 2)
		scene_leaks += L

/mob/verb/mark_lists()
	od_memory_mark("lists", 1)

/mob/verb/admin_off()
	scene_admin = 0

/proc/scene_count(path)
	for(var/list/row in od_memory_types(path, 0)["rows"])
		if(row["type"] == path)
			return row["count"]
	return 0

/proc/scene_say(name, value)
	world.log << "MEMTOOLS [name]=[value]"

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	fdel("memtools_out.log")
	scene_leaks += new /obj/leaky(loc)
	spawn(10)
		// The real map: turfs come and go with its size
		scene_say("turfs", scene_count(/turf/floor))
		world.maxx = 9
		world.maxy = 9
		scene_say("grown", scene_count(/turf/floor))
		world.maxx = 7
		world.maxy = 7
		scene_say("shrunk", scene_count(/turf/floor))
		var/list/totals = od_memory_totals()
		scene_say("sum", od_memory_types(null, 0)["objects"] - totals["objects"] - 1)
		scene_say("movables", "[totals["movables"] > 0] [totals["entities"] >= totals["movables"]] [totals["appearances"] > 0]")
		var/list/row = od_client_stats()[1]
		var/missing = ""
		for(var/key in row)
			if(isnull(row[key]))
				missing += "[key] "
		scene_say("client", "[row["client"] == client] entities [row["entities"] > 0] sent [row["sent_mb"] > 0] missing [missing || "none"]")
		od_memory_mark("start")
		scene_say("ready", 1)
