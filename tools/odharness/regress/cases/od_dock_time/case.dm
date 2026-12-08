// OpenDream only: time of dock() and undock() of /datum/od_grid (shuttle grids, stage 4). A 7x5 and a 40x25 ship,
// each with 500 objs on board, dock at 0 and 90 degrees (the turn sets dir and offsets of each atom). The times go to
// world.log ("TIME ..."); the golden only checks each is under 200 ms.

/turf/hull
/obj/cargo
	dir = NORTH

/datum/od_grid/timed

/proc/ms_since(start)
	return (world.tick_usage - start) * world.tick_lag

/proc/time_ship(w, h)
	var/x1 = 5
	var/y1 = 5
	for(var/turf/T in block(locate(x1, y1, 1), locate(x1 + w - 1, y1 + h - 1, 1)))
		new /turf/hull(T)
	for(var/i in 1 to 500)
		var/obj/cargo/C = new(locate(x1 + (i % w), y1 + (round(i / w) % h), 1))
		C.pixel_x = 3
	var/turf/port = locate(x1, y1, 1) // The ship's lower left corner, facing west
	var/turf/host = locate(59, 30, 1) // A host place, facing east
	var/datum/od_grid/timed/G = new(locate(x1, y1, 1), locate(x1 + w - 1, y1 + h - 1, 1))
	var/list/out = list()

	sleep(1)
	var/start = world.tick_usage
	G.undock()
	var/first = ms_since(start)
	world.log << "TIME [w]x[h] first undock (makes a level) [first] ms"

	for(var/turns in list(0, 1))
		sleep(1)
		var/dir = turns ? port.dir : WEST
		if(turns)
			port.dir = NORTH
			dir = NORTH
		start = world.tick_usage
		G.dock(port, dir, host, EAST, TRUE)
		var/dock_ms = ms_since(start)
		var/docked = G.docked
		sleep(1)
		start = world.tick_usage
		G.undock()
		var/undock_ms = ms_since(start)
		world.log << "TIME [w]x[h] dock at [turns * 90]: [dock_ms] ms, undock [undock_ms] ms"
		out += "[docked && !G.docked && dock_ms < 200 && undock_ms < 200]"
	regress_log("[w]x[h]", "[jointext(out, " ")] [first < 1000]")
	del G

/proc/regress_run()
	world.maxx = 100
	world.maxy = 80
	time_ship(7, 5)
	time_ship(40, 25)
