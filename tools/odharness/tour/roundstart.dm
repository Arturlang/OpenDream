// Start the round as soon as the MC is up, with no players (like the Start Now verb plus bypass_checks).
// With no client the MC sleeps the world after init (sleep_offline); unit tests turn that off the same way.
/datum/controller/subsystem/ticker/Initialize()
	. = ..()
	start_immediately = TRUE
	bypass_checks = TRUE
	Master.sleep_offline_after_initializations = FALSE
	world.log << "ODPROF start_now set at [REALTIMEOFDAY]"
