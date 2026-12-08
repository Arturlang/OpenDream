// Timing and memory cases for perf.py. The world writes its progress to progress_<engine>.txt, one line per
// step, and perf.py samples the process memory while each step runs.
//   B name                        timed case starts
//   T name iters ms ds            timed case ends: iterations, ms from world.tick_usage, ds from world.timeofday
//   M name / A name               memory case: baseline window starts / allocation starts
//   H name count / R name         memory case: held window starts / ends
//   G name base|held KiB          OD only: managed heap after a full collection (__od_gc_heap)
#ifdef OPENDREAM
#define PERF_ENGINE "od"
#else
#define PERF_ENGINE "byond"
#endif

/world
	fps = 20
	maxx = 20
	maxy = 20
	maxz = 1
	view = 5
	loop_checks = 0

var/perf_file = "progress_[PERF_ENGINE].txt"
// Percent of a tick, as world.tick_usage counts. Set from perf_config.txt.
var/perf_budget = 600
var/perf_settle = 5
// Passes over the timed cases. perf.py keeps the fastest pass of each, so the first pass can warm up the JIT.
var/perf_repeat = 1
var/list/perf_only = list()
var/list/perf_held = list()

/proc/perf_log(line)
	text2file("[line]\n", perf_file)

/proc/perf_config()
	var/list/cfg = params2list(file2text("perf_config.txt"))
	var/budget_s = text2num(cfg["budget"]) || 0.3
	perf_budget = budget_s * 1000 / world.tick_lag
	perf_settle = text2num(cfg["settle"]) || 5
	perf_repeat = text2num(cfg["repeat"]) || 1
	if(cfg["only"])
		perf_only = splittext(cfg["only"], ",")

/proc/perf_wanted(name)
	if(!length(perf_only))
		return TRUE
	for(var/part in perf_only)
		if(findtext(name, part))
			return TRUE
	return FALSE

// Starts at the beginning of a tick, so world.tick_usage counts from about 0
/proc/perf_begin(name)
	if(!perf_wanted(name))
		return FALSE
	perf_log("B\t[name]")
	sleep(world.tick_lag)
#ifdef OPENDREAM
	perf_alloc0 = __od_gc_stats()[1]
#endif
	return TRUE

var/perf_alloc0 = 0

/proc/perf_end(name, iters, tick_usage, ds)
#ifdef OPENDREAM
	// Bytes the server allocated for each run of the case (GC.GetTotalAllocatedBytes). Item 8 is the exact
	// count since the call in perf_begin(); an older server has only the MiB total, which a float rounds.
	var/list/stats = __od_gc_stats()
	var/alloc = (length(stats) >= 8 ? stats[8] : (stats[1] - perf_alloc0) * 1048576) / max(iters, 1)
	perf_log("T\t[name]\t[iters]\t[num2text(tick_usage * world.tick_lag, 12)]\t[ds]\t[num2text(alloc, 12)]")
#else
	perf_log("T\t[name]\t[iters]\t[num2text(tick_usage * world.tick_lag, 12)]\t[ds]")
#endif

/proc/perf_mem_begin(name)
	if(!perf_wanted(name))
		return FALSE
	perf_log("M\t[name]")
	sleep(perf_settle)
#ifdef OPENDREAM
	perf_log("G\t[name]\tbase\t[num2text(__od_gc_heap(), 12)]")
#endif
	perf_log("A\t[name]")
	return TRUE

/proc/perf_mem_hold(name, list/held, count)
	perf_held += list(held)
#ifdef OPENDREAM
	perf_log("G\t[name]\theld\t[num2text(__od_gc_heap(), 12)]")
#endif
	perf_log("H\t[name]\t[count]")
	sleep(perf_settle)
	perf_log("R\t[name]")

// Runs BODY in batches that double until a batch takes 1/64 of the budget, so the clock read is cheap
// next to the work. Time comes from world.tick_usage: the proc does not sleep, so the tick does not change.
#define PERF(NAME, BODY) \
	if(perf_begin(NAME)) { \
		var/__n = 0; var/__b = 1; var/__dt = 0; var/__t0 = world.tick_usage; var/__w0 = world.timeofday; \
		do { for(var/__i in 1 to __b) { BODY; } __n += __b; __dt = world.tick_usage - __t0; if(__dt * 64 < perf_budget) __b *= 2; } while(__dt < perf_budget); \
		perf_end(NAME, __n, __dt, world.timeofday - __w0); \
	}

// Keeps COUNT results of EXPR (EXPR can use __i) until the world ends. perf.py takes the memory change
// from the baseline window to the held window.
#define PERF_MEM(NAME, COUNT, EXPR) \
	if(perf_mem_begin(NAME)) { \
		var/list/__h = new /list(COUNT); \
		for(var/__i in 1 to COUNT) { __h[__i] = EXPR; } \
		perf_mem_hold(NAME, __h, COUNT); \
	}

/world/New()
	..()
	perf_config()
	perf_log("#START")
	spawn(10)
		// Timed cases first: the held objects would raise the memory the timed cases show
		for(var/pass in 1 to perf_repeat)
			perf_time_cases()
		perf_mem_cases()
		perf_log("#DONE")
