// od_memory_list_holders() has to count each list exactly once

/datum/keeper
	var/list/items
	var/list/other
	var/alist/pairs
	var/static/list/shared_by_all = list(1, 2)
/datum/keeper/child
/datum/keeper_too
	var/list/items

var/global/list/plain_global = list(1, 2, 3)

/proc/holder_row(name, since)
	for(var/list/row in od_memory_list_holders(null, 0, since)["rows"])
		if(row["holder"] == name)
			return row

/proc/lists_of(name)
	return holder_row(name)?["lists"] || 0

/proc/sleeps_with(list/argument)
	var/list/mine = list(1, 2, 3, 4)
	sleep(1000)
	return length(mine) + length(argument)

/proc/loops_over()
	for(var/list/inner in list(list(1), list(2), list(3)))
		sleep(1000)

/proc/with_static()
	var/static/list/kept_static = list(7)
	return kept_static

/proc/RunTest()
	var/list/kept = list()
	for(var/i in 1 to 10)
		var/datum/keeper/K = new
		K.items = list(1, 2, 3)
		kept += K
	var/datum/keeper/first = kept[1]
	var/list/row = holder_row("/datum/keeper.items")
	ASSERT(row["lists"] == 10 && row["items"] == 30 && row["shared"] == 0)
	// Each item takes 16 bytes, plus the list object
	ASSERT(row["kb"] > 30 * 16 / 1024 && row["kb"] < 3)

	// Subtypes and types with the same prefix get their own rows
	var/datum/keeper/child/C = new
	C.items = list(1)
	var/datum/keeper_too/T = new
	T.items = list(1)
	ASSERT(lists_of("/datum/keeper.items") == 10 && lists_of("/datum/keeper/child.items") == 1 && lists_of("/datum/keeper_too.items") == 1)
	ASSERT(length(od_memory_list_holders(/datum/keeper, 0)["rows"]) == 3)
	ASSERT(length(od_memory_list_holders("/datum/keeper", 0)["rows"]) == 3)
	ASSERT(length(od_memory_list_holders("keeper", 0)["rows"]) == 4)
	ASSERT(length(od_memory_list_holders("keeper", 1)["rows"]) == 1)

	// A list with two holders is only counted once
	var/list/both = first.items
	first.other = both
	row = holder_row("/datum/keeper.items")
	ASSERT(row["lists"] + lists_of("/datum/keeper.other") == 10)
	first.other = null
	ASSERT(holder_row("/datum/keeper.items")["shared"] == 1)
	both = null

	// Nested lists, as items, keys and values
	first.other = list(list(1), "a" = list(2, list(3)))
	first.pairs = alist("x" = list(4))
	ASSERT(lists_of("/datum/keeper.other") == 1 && lists_of("inside /datum/keeper.other") == 3)
	ASSERT(lists_of("/datum/keeper.pairs") == 1 && lists_of("inside /datum/keeper.pairs") == 1)
	ASSERT(length(od_memory_list_holders(/datum/keeper, 0)["rows"]) == 7)

	// Globals and statics
	ASSERT(lists_of("global.plain_global") == 1)
	ASSERT(lists_of("/datum/keeper.shared_by_all") == 1)
	with_static()
	ASSERT(lists_of("global.kept_static") == 1)

	// Running and sleeping procs, including lists a for loop hasn't reached yet
	ASSERT(lists_of("/proc/RunTest") >= 1)
	spawn(-1)
		sleeps_with(list(1, 2))
	ASSERT(lists_of("/proc/sleeps_with") == 2)
	spawn(-1)
		loops_over()
	ASSERT(lists_of("/proc/loops_over") == 3)

	// A list that only references itself is never freed
	var/unknown = lists_of("unknown")
	var/list/loop = list()
	loop += list(loop)
	loop[1] = loop
	loop = null
	ASSERT(lists_of("unknown") == unknown + 1)

	// The rows add up to every list, plus the list od_memory_totals() returned
	var/list/totals = od_memory_totals()
	var/list/all = od_memory_list_holders(null, 0)
	var/sum = 0
	for(row in all["rows"])
		sum += row["lists"]
	ASSERT(sum == all["lists"] && sum == totals["lists"] + totals["alists"] + 1)
	ASSERT(all["ms"] > 0 && all["items"] > 30 && all["kb"] > 0)

	// Growth since a mark
	od_memory_mark("cheap")
	ASSERT(isnull(od_memory_list_holders(null, 0, "cheap")) && isnull(od_memory_list_holders(null, 0, "none")))
	od_memory_mark("lists", 1)
	ASSERT(isnull(holder_row("/datum/keeper.items", "lists")))
	for(var/i in 2 to 6)
		first = kept[i]
		first.other = list(1)
	first.items = null
	row = holder_row("/datum/keeper.other", "lists")
	ASSERT(row["change"] == 5 && row["now"] == 6 && row["then"] == 1 && row["kb"] > 0)
	row = holder_row("/datum/keeper.items", "lists")
	ASSERT(row["change"] == -1 && row["now"] == 9 && row["then"] == 10)
	var/list/growth = od_memory_list_holders(/datum/keeper, 0, "lists")
	ASSERT(length(growth["rows"]) == 2 && growth["rows"][1]["holder"] == "/datum/keeper.other" && growth["age"] >= 0)
	T.items = null
	ASSERT(holder_row("/datum/keeper_too.items", "lists")["now"] == 0)
