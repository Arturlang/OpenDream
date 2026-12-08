// TGMC load benchmark director (perf.py load). No client: the round starts alone (tour/roundstart.dm), then this
// runs a fixed list of phases at one place on the ship and writes to load_<engine>.log:
//   PHASE <name> begin|end key=value ...
// perf.py reads the lines as they come and measures the server process for each phase. The work is the same on
// both engines (same counts, same place); the phases with a fixed length show if the server keeps up.
#ifdef OPENDREAM
#define LOAD_ENGINE "od"
#else
#define LOAD_ENGINE "byond"
#endif

// TGMC makes these rust_g calls. The built-in procs are enough here, and the same on both engines.
#ifdef file2text
#undef file2text
#endif
#ifdef text2file
#undef text2file
#endif

#define LOAD_MARINES 60
#define LOAD_XENOS 40
#define LOAD_SHOTS_PER_TICK 10

var/global/list/load_marines = list()
var/global/list/load_xenos = list()
var/global/list/load_floor = list()
var/global/turf/load_spot
var/global/load_watchers = 0

// One phase: real time against game time, and world.cpu each tick
var/global/load_phase_name
var/global/load_phase_real
var/global/load_phase_time
var/global/load_cpu_sum
var/global/load_cpu_max
var/global/load_cpu_over
var/global/load_cpu_samples
var/global/list/load_gc_start

/proc/load_log(text)
	text2file("[text]\n", "load_[LOAD_ENGINE].log")
#ifdef OPENDREAM
	world.log << "LOAD [text] (tick [round(world.time / world.tick_lag)])"
#endif

/proc/load_begin(name)
	load_phase_name = name
	load_phase_real = REALTIMEOFDAY
	load_phase_time = world.time
	load_cpu_sum = 0
	load_cpu_max = 0
	load_cpu_over = 0
	load_cpu_samples = 0
#ifdef OPENDREAM
	load_gc_start = __od_gc_stats()
#endif
	load_log("PHASE [name] begin")
	// perf.py load --procs a,b: proc self times of these phases, load_procs_<engine>_<phase>.tsv
	if(fexists("odtour_load_procs.txt") && findtext(file2text("odtour_load_procs.txt"), ",[name],"))
#ifdef OPENDREAM
		__od_proc_profile()
#else
		world.Profile(PROFILE_RESTART)
#endif
	spawn(0)
		while(load_phase_name == name)
			var/c = world.cpu
			load_cpu_sum += c
			load_cpu_max = max(load_cpu_max, c)
			if(c > 100)
				load_cpu_over++
			load_cpu_samples++
			sleep(world.tick_lag)

/proc/load_end(extra = "")
	var/real = (REALTIMEOFDAY - load_phase_real) / 10
	var/game = (world.time - load_phase_time) / 10
	var/name = load_phase_name
	load_phase_name = null
	if(fexists("odtour_load_procs.txt") && findtext(file2text("odtour_load_procs.txt"), ",[name],"))
		var/out = "load_procs_[LOAD_ENGINE]_[name].tsv"
		fdel(out)
#ifdef OPENDREAM
		__od_proc_profile(out)
#else
		// name, self, total, real, over, calls for each proc after the 6 column names; self in seconds
		var/list/prof = world.Profile(PROFILE_STOP)
		var/list/lines = list()
		for(var/i = 7; i + 5 <= length(prof); i += 6)
			lines += "[prof[i]]\t[prof[i + 1] * 1000]"
		text2file(jointext(lines, "\n") + "\n", out)
#endif
#ifdef OPENDREAM
	// GC change over the phase (OD only): MiB allocated, collections by generation, ms the runtime was stopped
	var/list/gc = __od_gc_stats()
	var/gc_text = "alloc_mb=[round(gc[1] - load_gc_start[1], 0.1)] gc0=[gc[2] - load_gc_start[2]] gc1=[gc[3] - load_gc_start[3]] gc2=[gc[4] - load_gc_start[4]] gc_pause_ms=[round(gc[5] - load_gc_start[5], 0.1)]"
	// Atom appearance var sets and those seen before (env OPENDREAM_TRANSITION_STATS=1 on the server; PERF-9 lead A)
	if(length(gc) >= 10 && gc[9] > load_gc_start[9])
		gc_text += " app_sets=[num2text(gc[9] - load_gc_start[9], 12)] app_seen=[num2text(gc[10] - load_gc_start[10], 12)]"
	extra = extra ? "[extra] [gc_text]" : gc_text
#endif
	load_log("PHASE [name] end real_s=[real] game_s=[game] ticks=[load_cpu_samples] cpu_avg=[load_cpu_samples ? round(load_cpu_sum / load_cpu_samples, 0.1) : 0] cpu_max=[round(load_cpu_max, 0.1)] ticks_over=[load_cpu_over][extra ? " [extra]" : ""]")

/world/New()
	. = ..()
	spawn(0)
		load_run()

/proc/load_run()
	fdel("load_[LOAD_ENGINE].log")
	while(!length(GLOB.latejoin) || SSticker.current_state < GAME_STATE_PLAYING)
		sleep(10)
	rand_seed(1)

	// The same place on both engines: the latejoin point with the least x, then y
	var/turf/spot
	for(var/atom/point as anything in GLOB.latejoin)
		var/turf/T = get_turf(point)
		if(!spot || T.x < spot.x || (T.x == spot.x && T.y < spot.y))
			spot = T
	for(var/turf/open/T in range(9, spot))
		if(!T.density && !isspaceturf(T) && !(locate(/obj/structure) in T) && !(locate(/obj/machinery) in T))
			load_floor += T
	load_spot = spot
	load_log("NOTE spot [spot.x],[spot.y],[spot.z] floor [length(load_floor)] nodes [length(GLOB.all_nodes)]")

	// perf.py load --client: a player watches the place as an observer, so the server sends it all that happens
	if(fexists("odtour_load_client.txt"))
		load_log("WAITCLIENT")
		var/want = text2num(file2text("odtour_load_client.txt")) || 1
		var/patience = 0
		while(length(GLOB.clients) < want && patience++ < 240)
			sleep(5)
		sleep(30)
		for(var/client/C as anything in GLOB.clients)
			var/mob/dead/observer/O = new(spot)
			O.key = C.key
			load_watchers++
		sleep(50) // the client loads the view
	load_log("NOTE watchers [load_watchers]")

	// The round start work ends: 2 s of ticks under 30% (30 s at most)
	var/quiet = 0
	var/waited = 0
	while(quiet < 2 SECONDS && waited < 30 SECONDS)
		quiet = world.cpu < 30 ? quiet + world.tick_lag : 0
		waited += world.tick_lag
		sleep(world.tick_lag)
	load_log("NOTE quiet after [waited / 10] s")

	load_begin("idle_before")
	sleep(50)
	load_end()

	// Dressed marines, as the join menu makes them
	load_begin("spawn_marines")
	for(var/i in 1 to LOAD_MARINES)
		var/mob/living/carbon/human/M = new(load_floor[(i * 7) % length(load_floor) + 1])
		var/datum/outfit/outfit = new /datum/outfit/job/marine/standard
		outfit.equip(M)
		M.status_flags |= GODMODE // the fight goes on for the whole phase
		load_marines += M
	load_end("count=[LOAD_MARINES]")

	load_begin("crowd_idle")
	sleep(50)
	load_end()

	// AI xenos hunt the marines: pathing, moves, attacks, their animations and sounds
	load_begin("spawn_xenos")
	for(var/i in 1 to LOAD_XENOS)
		var/mob/living/carbon/xenomorph/X = new /mob/living/carbon/xenomorph/runner/ai(load_floor[(i * 11) % length(load_floor) + 1])
		load_xenos += X
	load_end("count=[LOAD_XENOS]")

	load_begin("xeno_fight")
	var/moved = 0
	for(var/second in 1 to 10)
		var/list/before = list()
		for(var/mob/X as anything in load_xenos)
			before += X.loc
		sleep(10)
		for(var/i in 1 to length(load_xenos))
			var/mob/X = load_xenos[i]
			if(!QDELETED(X) && X.loc != before[i])
				moved++
	var/alive = 0
	for(var/mob/living/X as anything in load_xenos)
		if(!QDELETED(X) && X.stat != DEAD)
			alive++
	load_end("xeno_moves_seen=[moved] xenos_alive=[alive]")

	// Rifle fire: projectiles made, flown and hit each tick
	load_begin("gunfire")
	var/shots = 0
	var/end = world.time + 100
	while(world.time < end)
		for(var/i in 1 to LOAD_SHOTS_PER_TICK)
			var/mob/shooter = load_marines[(shots % length(load_marines)) + 1]
			var/atom/target = load_floor[(shots * 13) % length(load_floor) + 1]
			if(!isturf(shooter.loc) || target == shooter.loc)
				shots++
				continue
			var/atom/movable/projectile/P = new(shooter.loc)
			P.generate_bullet(/datum/ammo/bullet/rifle)
			P.fire_at(target, shooter, shooter, P.ammo.max_range, P.ammo.shell_speed)
			shots++
		sleep(world.tick_lag)
	load_end("shots=[shots]")

	// Explosions and fire: many turfs and movables change in a few ticks
	load_begin("explosions")
	for(var/i in 1 to 10)
		var/turf/T = load_floor[(i * 17) % length(load_floor) + 1]
		explosion(T, 0, 0, 3, 5, 0, adminlog = FALSE, silent = TRUE)
		if(i % 2)
			flame_radius(2, T)
		sleep(5)
	sleep(30)
	load_end()

	load_begin("cleanup")
	for(var/mob/M as anything in load_xenos + load_marines)
		if(!QDELETED(M))
			qdel(M)
	load_xenos.Cut()
	load_marines.Cut()
	sleep(30)
	load_end()

	load_begin("idle_after")
	sleep(30)
	load_end()
	load_log("DONE")
