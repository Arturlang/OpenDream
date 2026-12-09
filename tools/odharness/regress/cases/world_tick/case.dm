// TG-23: OD never called world/Tick(). /tg/ sets GLOB.last_maptick_time there; it stayed 0, so each
// move loop was timed in the past and its first step came in the same tick (diagonal drift jumped).
// BYOND: Tick() runs once a tick, after the sleeping procs, before the map goes out; it does not hold
// the tick when it sleeps.

/world
	fps = 20
	loop_checks = 0

var/tick_calls = 0
var/tick_time = -1
var/tick_usage_seen = -1
var/tick_usr = "unset"
var/tick_sleeps = 0
var/tick_sleep_ends = 0
var/list/tick_order = null

/world/Tick()
	tick_calls++
	tick_time = world.time
	tick_usage_seen = world.tick_usage
	tick_usr = "[usr]"
	if(tick_order)
		tick_order += "T[world.time / world.tick_lag]"
	if(tick_sleeps > 0)
		tick_sleeps--
		sleep(3)
		tick_sleep_ends++

/proc/cpu_busy(pct)
	var/end = world.tick_usage + pct
	while(world.tick_usage < end)
		pass()

/proc/pass()

/proc/regress_run()
	sleep(5)
	regress_log("called", tick_calls > 0)
	regress_log("usr", tick_usr == "" ? "null" : tick_usr)

	// One call a tick; from a proc woken by sleep, the last call was the tick before
	var/c0 = tick_calls
	var/list/lag = list()
	for(var/i in 1 to 10)
		sleep(world.tick_lag)
		lag["[round((world.time - tick_time) / world.tick_lag)]"]++
	regress_log("calls_in_10_ticks", tick_calls - c0)
	var/list/lags = list()
	for(var/k in lag)
		lags += "[k]x[lag[k]]"
	regress_log("ticks_since_last_call", jointext(lags, ","))

	// Order: a proc woken each tick, then Tick() in the same tick
	tick_order = list()
	var/t0 = world.time / world.tick_lag
	for(var/i in 1 to 3)
		sleep(world.tick_lag)
		tick_order += "S[world.time / world.tick_lag]"
	sleep(world.tick_lag)
	var/list/order = list()
	for(var/e in tick_order)
		var/n = text2num(copytext(e, 2)) - t0
		order += "[copytext(e, 1, 2)][n]"
	tick_order = null
	regress_log("order", jointext(order, " "))

	// tick_usage in Tick() includes the work of procs woken in that tick
	sleep(world.tick_lag)
	cpu_busy(40)
	sleep(world.tick_lag)
	regress_log("tick_usage_after_40", tick_usage_seen >= 40 ? "40 or more" : "[round(tick_usage_seen)]")

	// A sleeping Tick() does not hold the tick; the next ticks still call it once each
	tick_sleeps = 3
	var/w0 = world.time
	c0 = tick_calls
	for(var/i in 1 to 10)
		sleep(world.tick_lag)
	regress_log("sleeping_tick_time", round((world.time - w0) / world.tick_lag))
	regress_log("sleeping_tick_calls", tick_calls - c0)
	regress_log("sleeping_tick_ends", tick_sleep_ends)
