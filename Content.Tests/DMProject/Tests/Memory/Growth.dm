// od_memory_mark() and od_memory_growth(): what is left since a mark shows, what is gone again doesn't

/datum/leaky
/datum/leaky/more

/proc/growth_of(mark, path)
	for(var/list/row in od_memory_growth(mark, path, 0)["rows"])
		if(row["type"] == path)
			return row["change"]
	return 0

/proc/total_change(mark, name)
	for(var/list/row in od_memory_growth(mark)["totals"])
		if(row["name"] == name)
			return row["change"]

/proc/sleeper()
	sleep(1000)

/proc/spawner()
	set waitfor = 0
	spawn(1000)
		world.log << "never"

/proc/waiting_change(mark, name)
	for(var/list/row in od_memory_growth(mark)["procs"])
		if(findtext(row["proc"], name))
			return row["change"]
	return 0

/proc/RunTest()
	ASSERT(isnull(od_memory_growth("none")))
	var/list/kept = list(new /datum/leaky)
	od_memory_mark("a")
	ASSERT(growth_of("a", /datum/leaky) == 0)

	var/datum/leaky/D = new
	ASSERT(growth_of("a", /datum/leaky) == 1)
	del(D)
	ASSERT(growth_of("a", /datum/leaky) == 0)

	for(var/i in 1 to 3)
		kept += new /datum/leaky
	for(var/i in 1 to 7)
		kept += new /datum/leaky/more
	od_memory_mark("b")
	kept += new /datum/leaky
	var/list/growth = od_memory_growth("a", /datum/leaky)
	var/list/first = growth["rows"][1]
	ASSERT(length(growth["rows"]) == 2)
	ASSERT(first["type"] == /datum/leaky/more && first["change"] == 7 && first["now"] == 7 && first["then"] == 0)
	ASSERT(growth_of("a", /datum/leaky) == 4 && growth_of("b", /datum/leaky) == 1 && growth_of("b", /datum/leaky/more) == 0)
	ASSERT(length(od_memory_growth("a", /datum/leaky, 1)["rows"]) == 1)

	// Fewer than at the mark
	kept.Cut()
	ASSERT(growth_of("b", /datum/leaky) == -4)
	ASSERT(total_change("b", "datums") == -11)

	ASSERT(length(od_memory_marks()) == 2 && od_memory_marks()["a"] >= 0)
	ASSERT(od_memory_unmark("a") && !od_memory_unmark("a"))
	ASSERT(isnull(od_memory_growth("a")))

	// Procs that wait
	od_memory_mark()
	for(var/i in 1 to 4)
		spawn(-1)
			sleeper()
	spawner()
	ASSERT(waiting_change("mark", "sleeper") == 4)
	ASSERT(waiting_change("mark", "spawner") == 1)
	var/list/waiting = od_sleeping_procs(1)
	ASSERT(waiting["sleeping"] >= 4 && waiting["spawned"] >= 1 && length(waiting["rows"]) == 1)

	// The tools must not leak themselves (1: the list of the first totals)
	od_memory_mark("self")
	var/list/before = od_memory_totals()
	for(var/i in 1 to 20)
		od_memory_types(null, 20, 1)
		od_memory_growth("self")
		od_memory()
		od_sleeping_procs()
		od_proc_times()
		od_client_stats()
	ASSERT(od_memory_totals()["objects"] == before["objects"] + 1)

	var/list/now = od_memory()
	ASSERT(now["working_set_mb"] > 10 && now["private_mb"] > 10 && now["heap_mb"] > 1)
	ASSERT(now["machine_total_mb"] > now["machine_free_mb"] && now["machine_free_mb"] > 0 && now["uptime"] > 0)
