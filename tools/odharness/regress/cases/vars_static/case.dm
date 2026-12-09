// LOG-1: /tg/ duplicate_object (code/__HELPERS/duplicating.dm:77) copies vars with "copy.vars[v] = original.vars[v]"
// in a loop over original.vars. /mob has "var/static/next_mob_id". OD listed and read a static var in vars but
// would not set it ("Cannot set value of undefined var") and "in vars" was false for it.
/datum/thing
	var/plain = 1
	var/static/s = 5
	var/global/g = 7
	var/const/c = 9

/proc/regress_run()
	var/datum/thing/a = new
	var/datum/thing/b = new
	var/list/names = list()
	for(var/v in a.vars)
		if(v in list("plain", "s", "g", "c"))
			names += v
	// Sorted: BYOND lists the const first (c,plain,s,g); OD in another order (not this bug)
	for(var/i in 2 to length(names))
		for(var/j = i, j > 1 && sorttext(names[j - 1], names[j]) < 0, j--)
			names.Swap(j - 1, j)
	regress_log("listed", jointext(names, ","))
	regress_log("len has more", length(a.vars) >= 2)
	for(var/v in list("plain", "s", "g", "c"))
		regress_log("[v] in vars", (v in a.vars))
		regress_log("[v] read", a.vars[v])
	try
		b.vars["s"] = 6
		regress_log("set s", "[a.s] [b.s]")
	catch
		regress_log("set s", "runtime")
	try
		b.vars["g"] = 8
		regress_log("set g", "[a.g] [b.g]")
	catch
		regress_log("set g", "runtime")
	try
		b.vars["c"] = 10
		regress_log("set c", "[b.c]")
	catch
		regress_log("set c", "runtime")
	// The tg loop: copy every var through vars
	var/errors = 0
	for(var/v in a.vars)
		if(v in list("type", "parent_type", "vars"))
			continue
		try
			b.vars[v] = a.vars[v]
		catch
			errors++
	regress_log("copy loop errors", errors)
	regress_log("after copy", "[b.plain] [b.s] [b.g]")
