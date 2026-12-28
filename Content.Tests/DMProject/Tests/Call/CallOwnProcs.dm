// OpenDream's own procs can be called by path, like admin proc call tools do

/proc/wrap(name, list/arguments)
	return call("/proc/[name]")(arglist(arguments))

/proc/RunTest()
	ASSERT(text2path("/proc/od_proc_times") == /proc/od_proc_times)
	ASSERT(islist(call("/proc/od_proc_times")("get", 50)))
	ASSERT(islist(call(/proc/od_proc_times)("get", 50)))
	ASSERT(islist(call(text2path("/proc/od_memory"))()))
	for(var/name in list("od_memory", "od_memory_totals", "od_memory_types", "od_sleeping_procs", "od_proc_times", "od_client_stats"))
		ASSERT(islist(wrap(name, list())))
	ASSERT(text2path("/proc/get_step_world"))
