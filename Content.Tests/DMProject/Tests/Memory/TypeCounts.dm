// od_memory_types(): the counts are kept as objects come and go, so check each way they can change

/datum/counted
/datum/counted/child
/datum/counted_other
/datum/counted/holder
	var/list/items
/obj/counted
/turf/counted

/proc/count_of(path)
	for(var/list/row in od_memory_types(path, 0)["rows"])
		if(row["type"] == path)
			return row["count"]
	return 0

/proc/size_row(path)
	for(var/list/row in od_memory_types(path, 0, 1)["rows"])
		if(row["type"] == path)
			return row

/proc/RunTest()
	world.maxx = 5
	world.maxy = 5
	world.maxz = 1

	ASSERT(count_of(/datum/counted) == 0)
	var/list/kept = list()
	for(var/i in 1 to 10)
		kept += new /datum/counted
	kept += new /datum/counted/child
	kept += new /datum/counted_other
	ASSERT(count_of(/datum/counted) == 10)

	// A path takes its subtypes and no other type that starts the same; a text is found anywhere
	var/list/result = od_memory_types(/datum/counted)
	ASSERT(result["types"] == 2 && result["objects"] == 11)
	ASSERT(od_memory_types("/datum/counted")["objects"] == 11)
	ASSERT(od_memory_types("counted")["objects"] == 12)
	result = od_memory_types("counted", 1)
	ASSERT(length(result["rows"]) == 1 && result["types"] == 3)
	ASSERT(result["rows"][1]["type"] == /datum/counted)

	del(kept[1])
	ASSERT(count_of(/datum/counted) == 9)
	kept.Cut()
	ASSERT(count_of(/datum/counted) == 0)

	// A turf keeps its object and takes another type
	var/turf/T = locate(1, 1, 1)
	var/before = count_of(/turf)
	new /turf/counted(T)
	ASSERT(count_of(/turf/counted) == 1 && count_of(/turf) == before - 1)
	new /turf(T)
	ASSERT(count_of(/turf/counted) == 0 && count_of(/turf) == before)
	world.maxx = 6
	ASSERT(count_of(/turf) == before + 5)

	var/obj/counted/O = new(T)
	ASSERT(count_of(/obj/counted) == 1)
	del(O)
	ASSERT(count_of(/obj/counted) == 0)

	// Every object the engine has is of some type. The list of totals is one more by then.
	var/list/totals = od_memory_totals()
	ASSERT(od_memory_types(null, 0)["objects"] == totals["objects"] + 1)

	// Sizes: a list only the holder has is the holder's; one that something else has too isn't
	var/datum/counted/holder/H = new
	H.items = new /list(5000)
	var/list/row = size_row(/datum/counted/holder)
	world.log << "holder: [row["kb"]] KB, lists [row["lists_kb"]] KB"
	// 16 bytes an item; the storage may have room for more
	ASSERT(row["lists_kb"] > 5000 * 16 / 1024 && row["lists_kb"] < 10000 * 16 / 1024)
	ASSERT(row["kb"] > 0.05 && row["kb"] < 1)
	var/list/shared = H.items
	row = size_row(/datum/counted/holder)
	ASSERT(row["lists_kb"] == 0)
	ASSERT(od_memory_types(null, 1, 1)["list_items"] >= 5000)
	ASSERT(size_row(/list)["kb"] > 5000 * 16 / 1024)
	ASSERT(length(shared) == 5000)
