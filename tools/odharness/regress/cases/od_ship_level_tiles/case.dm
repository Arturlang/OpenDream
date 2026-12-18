// OpenDream only (PERF-44, golden by hand): a ship's first undock made a map-size level and set a grid tile for each of
// its turfs, then cleared them all (130,000 tiles on /tg/ NebulaStation: 60 ms on the server and a state the clients
// stalled on). Now a ship level gets no tiles but its ship's, also when the game makes the level itself (world.maxz + 1
// then use_level() in the same tick, as /tg/ does). Counted by the engine's tile updates (__od_grid_stats).

/world
	maxx = 100
	maxy = 100
	turf = /turf/space
	fps = 20

/turf/space
/turf/shipfloor

/proc/tiles_set(list/s)
	for(var/line in s["parts"])
		var/list/p = splittext(line, " ")
		if(p[1] == "tiles.set_count")
			return text2num(p[3])
	return 0

/proc/regress_run()
	for(var/turf/T in block(locate(10, 10, 1), locate(14, 14, 1)))
		new /turf/shipfloor(T)
	for(var/turf/T in block(locate(30, 10, 1), locate(34, 14, 1)))
		new /turf/shipfloor(T)
	sleep(world.tick_lag * 2)

	// The engine's own new level
	var/datum/od_grid/G = new(locate(10, 10, 1), locate(14, 14, 1))
	__od_grid_stats("on")
	G.undock()
	sleep(world.tick_lag * 2)
	var/n1 = tiles_set(__od_grid_stats("get"))
	__od_grid_stats("off")
	regress_log("first undock tiles under 200", n1 < 200)

	// The game's own level, as /tg/ makes it
	var/datum/od_grid/G2 = new(locate(30, 10, 1), locate(34, 14, 1))
	__od_grid_stats("on")
	world.maxz += 1
	G2.use_level(world.maxz)
	G2.undock()
	sleep(world.tick_lag * 2)
	var/n2 = tiles_set(__od_grid_stats("get"))
	__od_grid_stats("off")
	regress_log("game level tiles under 200", n2 < 200)
	regress_log("ships fly", "[G.docked] [G2.docked] [length(G.turfs)] [length(G2.turfs)]")
	world.log << "TILES first [n1] game [n2]"
