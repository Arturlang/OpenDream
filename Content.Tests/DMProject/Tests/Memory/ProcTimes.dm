// od_proc_times(): start, stop and get, and od_memory_report()

/proc/busy()
	var/total = 0
	for(var/i in 1 to 20000)
		total += i
	return total

/proc/times_row(list/result, name)
	for(var/list/row in result["rows"])
		if(findtext(row["proc"], name))
			return row

/proc/RunTest()
	var/list/result = od_proc_times("start")
	ASSERT(result["running"] && !length(result["rows"]))
	for(var/i in 1 to 3)
		busy()
	result = od_proc_times("get", 0)
	ASSERT(result["running"] && result["seconds"] >= 0)
	var/list/row = times_row(result, "/proc/busy")
	ASSERT(row["calls"] == 3 && row["self_ms"] > 0 && row["self_ms"] <= result["total_ms"])
	ASSERT(abs(row["average_ms"] * 3 - row["self_ms"]) < 0.01)

	// The numbers stay after the stop
	ASSERT(!od_proc_times("stop")["running"])
	busy()
	ASSERT(times_row(od_proc_times("get", 0), "/proc/busy")["calls"] == 3)
	od_proc_times("start")
	ASSERT(isnull(times_row(od_proc_times("stop", 0), "/proc/busy")))

	od_memory_mark("report")
	ASSERT(od_memory_report("tmp_memory/report.txt") > 0)
	ASSERT(od_memory_report("tmp_memory/report.txt", 1, 5) > 0)
	var/text = file2text("tmp_memory/report.txt")
	fdel("tmp_memory/")
	for(var/part in list("working_set_mb", "== totals", "== types (", "== sleeping procs", "== clients", "== types since report"))
		ASSERT(findtext(text, part))
	ASSERT(length(splittext(text, "==== ")) == 3)
