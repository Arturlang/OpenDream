// The od_memory procs accept numbers as text, since admin proc call tools can pass them that way

/datum/a
/datum/b
/datum/c

/proc/first()
	return 1

/proc/second()
	return 2

/proc/waits_a()
	sleep(1000)

/proc/waits_b()
	sleep(1000)

/proc/rows(list/result)
	return length(result["rows"])

/proc/RunTest()
	od_memory_mark("text")
	var/list/kept = list(new /datum/a, new /datum/b, new /datum/c)
	ASSERT(rows(od_memory_types("/datum", "2")) == 2)
	ASSERT(rows(od_memory_types("/datum", "lots")) >= 3)
	ASSERT(isnull(od_memory_types("/datum", "2", "0")["list_items"]))
	ASSERT(!isnull(od_memory_types("/datum", "2", "1")["list_items"]))
	ASSERT(rows(od_memory_growth("text", "/datum", "2")) == 2)
	ASSERT(rows(od_memory_growth("text", "/datum", "lots")) >= 3)

	spawn(-1)
		waits_a()
	spawn(-1)
		waits_b()
	ASSERT(rows(od_sleeping_procs("1")) == 1)
	ASSERT(rows(od_sleeping_procs("lots")) >= 2)

	od_proc_times("start")
	first()
	second()
	ASSERT(rows(od_proc_times("get", "1")) == 1)
	ASSERT(rows(od_proc_times("get", "lots")) >= 2)
	od_proc_times("stop")
	ASSERT(length(kept) == 3)
