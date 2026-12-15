// tground probe: included after tgstation.dme (see README.md). It waits for the lobby and a player, readies the
// player through the procs of the lobby's Ready button (lobby_menu.dm "ready_toggle"), starts the round as the
// admin Start Now verb does, waits for the spawn, then watches the MC for ODROUND_WATCH deciseconds of game time.
// Lines start with "ODROUND " in world.log; tground.py reads them.
#define ODROUND_WATCH 600

var/global/__odround_started = __odround_start()

/// Other probe files add subtypes; each runs after the spawn
/datum/odround_extra/proc/run(client/C)

/// Sets the player's "Zero-g pixel movement" menu pick (for this session, as a game's winset) and waits until the
/// server reads it. The zero-g walk runs only for players with it on (off by default).
/proc/__odround_zg_pick(client/C, on)
	winset(C, "opendream_zerogwalk", "is-checked=[on ? "true" : "false"]")
	var/until = world.time + 50
	while(C && world.time < until && od_zerog_walk(C) != !!on)
		sleep(world.tick_lag)
	. = C && od_zerog_walk(C) == !!on
	__odround_log("zg pick [on] read=[C ? od_zerog_walk(C) : "no client"]")

/// The same for "Pixel movement with gravity"
/proc/__odround_grav_pick(client/C, on)
	winset(C, "opendream_gravwalk", "is-checked=[on ? "true" : "false"]")
	var/until = world.time + 50
	while(C && world.time < until && od_grav_walk(C) != !!on)
		sleep(world.tick_lag)
	. = C && od_grav_walk(C) == !!on
	__odround_log("grav pick [on] read=[C ? od_grav_walk(C) : "no client"]")

/proc/__odround_log(text)
	world.log << "ODROUND [text]"

/proc/__odround_start()
	spawn(0)
		__odround_run()
	return 1

/proc/__odround_run()
	// The lobby: MC init done and a player there
	while(!SSticker || SSticker.current_state != GAME_STATE_PREGAME || !length(GLOB.new_player_list))
		sleep(5)
	var/mob/dead/new_player/player
	for(var/mob/dead/new_player/P as anything in GLOB.new_player_list)
		if(P.client)
			player = P
			break
	while(!player)
		sleep(5)
		for(var/mob/dead/new_player/P as anything in GLOB.new_player_list)
			if(P.client)
				player = P
				break
	var/ckey = player.ckey
	var/priority0 = initial(SSticker.priority)
	__odround_log("lobby t=[world.time] player=[ckey] priority=[SSticker.priority]")

	// The Ready button: lobby_menu.dm ui_act("ready_toggle")
	player.auto_deadmin_on_ready_or_latejoin()
	player.ready()
	__odround_log("ready t=[world.time] ready=[player.ready] priority=[json_encode(SSticker.priority)]")
	SSticker.start_immediately = TRUE

	var/deadline = world.time + 1200
	while(SSticker.current_state != GAME_STATE_PLAYING && world.time < deadline)
		sleep(5)
	if(SSticker.current_state != GAME_STATE_PLAYING)
		__odround_log("FAIL round did not start (state [SSticker.current_state]) priority=[json_encode(SSticker.priority)]")
		return
	var/client/C = GLOB.directory[ckey]
	while(world.time < deadline && !isliving(C?.mob))
		sleep(5)
		C = GLOB.directory[ckey]
	__odround_log("spawned t=[world.time] mob=[C?.mob ? C.mob.type : "none"] living=[isliving(C?.mob)]")

	// More checks from other probe files (tgdrift.py): each subtype's run(), in turn, before the watch
	for(var/T in subtypesof(/datum/odround_extra))
		var/datum/odround_extra/E = new T
		E.run(C)

	var/t0 = world.time
	var/real0 = REALTIMEOFDAY
	var/iter0 = Master.iteration
	var/bad_priority = 0
	while(world.time < t0 + ODROUND_WATCH)
		sleep(10)
		if(SSticker.priority != priority0)
			bad_priority++
	var/game_ds = world.time - t0
	var/real_ds = REALTIMEOFDAY - real0
	var/dilation = game_ds > 0 ? round((real_ds - game_ds) * 100 / game_ds, 1) : -1
	__odround_log("result game_ds=[game_ds] real_ds=[real_ds] dilation=[dilation] iterations=[Master.iteration - iter0] priority=[json_encode(SSticker.priority)] initial=[priority0] bad_priority_samples=[bad_priority] tg_dilation_avg=[round(SStime_track.time_dilation_avg, 1)]")
	__odround_log("DONE")

#undef ODROUND_WATCH
