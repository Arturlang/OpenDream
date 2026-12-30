// od_memory_list_makers() reports which line created the lists that still exist

/datum/makes_in_new
	var/list/items = list(1, 2)

/proc/makes_one()
	return list(1, 2, 3)

/proc/makes_two()
	. = list()
	. += list(list(1))
	. += list(list(2))

/proc/makes_builtin()
	return splittext("a b c", " ")

/proc/makes_alist()
	return alist("a" = 1)

/proc/maker_rows(name, since)
	. = list()
	for(var/list/row in od_memory_list_makers("get", null, 0, since)["rows"])
		if(row["proc"] == name)
			. += list(row)

/proc/made_by(name)
	. = 0
	for(var/list/row in maker_rows(name))
		. += row["lists"]

/proc/RunTest()
	var/list/kept = list()
	var/list/result = od_memory_list_makers()
	ASSERT(!result["running"] && !length(result["rows"]) && !result["seconds"])
	kept += list(makes_one())
	ASSERT(od_memory_list_makers("start")["running"])
	ASSERT(made_by("/proc/makes_one") == 0 && made_by("before the start") >= 2)

	for(var/i in 1 to 5)
		kept += list(makes_one())
	makes_one()
	var/list/rows = maker_rows("/proc/makes_one")
	ASSERT(length(rows) == 1)
	var/list/row = rows[1]
	ASSERT(row["lists"] == 5 && row["items"] == 15 && row["kb"] > 0)
	ASSERT(findtext(row["line"], "ListMakers.dm:7"))

	// Each line has its own row
	kept += list(makes_two())
	rows = maker_rows("/proc/makes_two")
	ASSERT(length(rows) == 3 && made_by("/proc/makes_two") == 3)

	kept += list(makes_builtin(), makes_alist())
	ASSERT(made_by("/proc/makes_builtin") == 1 && made_by("/proc/makes_alist") == 1)
	var/datum/makes_in_new/M = new
	ASSERT(length(M.items) == 2)
	ASSERT(length(od_memory_list_makers("get", /datum/makes_in_new, 0)["rows"]) == 1)
	ASSERT(length(od_memory_list_makers("get", "makes_", 0)["rows"]) == 7)
	ASSERT(length(od_memory_list_makers("get", "makes_", 2)["rows"]) == 2)

	// The rows add up to every list, plus the list od_memory_totals() returned
	var/list/totals = od_memory_totals()
	result = od_memory_list_makers("get", null, 0)
	var/sum = 0
	for(row in result["rows"])
		sum += row["lists"]
	ASSERT(sum == result["lists"] && sum == totals["lists"] + totals["alists"] + 1)

	// Growth since a mark
	od_memory_mark("made")
	kept += list(makes_one(), makes_one())
	row = maker_rows("/proc/makes_one", "made")[1]
	ASSERT(row["change"] == 2 && row["now"] == 7 && row["then"] == 5)
	kept.Cut()
	row = maker_rows("/proc/makes_one", "made")[1]
	ASSERT(row["change"] == -5 && row["now"] == 0 && row["then"] == 5)
	ASSERT(isnull(od_memory_list_makers("get", null, 0, "none")))

	// Restarting clears the data, so older marks can't be compared
	od_memory_list_makers("start")
	ASSERT(isnull(od_memory_list_makers("get", null, 0, "made")))
	ASSERT(!od_memory_list_makers("stop")["running"])
	kept += list(makes_one())
	ASSERT(!length(od_memory_list_makers()["rows"]))

	// The tools must not leak. The extra object is the "before" list.
	od_memory_list_makers("start")
	od_memory_mark("self", 1)
	var/list/before = od_memory_totals()
	for(var/i in 1 to 10)
		od_memory_list_holders(null, 20)
		od_memory_list_holders(null, 20, "self")
		od_memory_list_makers("get", null, 20)
		od_memory_list_makers("get", null, 20, "self")
	ASSERT(od_memory_totals()["objects"] == before["objects"] + 1)

	ASSERT(od_memory_report("tmp_origins/report.txt", 1, 5) > 0)
	var/text = file2text("tmp_origins/report.txt")
	fdel("tmp_origins/")
	ASSERT(findtext(text, "== lists by holder") && findtext(text, "== lists by maker"))
	od_memory_list_makers("stop")
