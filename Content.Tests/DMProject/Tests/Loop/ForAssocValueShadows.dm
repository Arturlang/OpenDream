// In for(var/k, v in L), v is a new local even when src or a global has a var v (BYOND 516).
// tg: for(var/job_title, priority in job_info) in a subsystem proc must not write src.priority (TG-41).
var/global/assoc_shadow_global = 11

/datum/assoc_shadow
	var/priority = 200

/datum/assoc_shadow/proc/loop_src()
	var/list/L = list("a" = 3, "b" = null)
	var/n = 0
	for(var/job_title, priority in L)
		n += isnull(priority) ? 10 : priority
	return n

/datum/assoc_shadow/proc/loop_global()
	var/list/L = list("a" = 4)
	var/seen
	for(var/k, assoc_shadow_global in L)
		seen = assoc_shadow_global
	return seen

/datum/assoc_shadow/proc/loop_no_var()
	var/k
	for(k, priority in list("a" = 5))
		k = null
	return priority

/proc/RunTest()
	var/datum/assoc_shadow/D = new
	ASSERT(D.loop_src() == 13)
	ASSERT(D.priority == 200)
	ASSERT(D.loop_global() == 4)
	ASSERT(assoc_shadow_global == 11)
	// With no var/ the value goes into the existing var
	D.loop_no_var()
	ASSERT(D.priority != 200)
