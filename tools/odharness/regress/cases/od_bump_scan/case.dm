// OpenDream only (golden by hand; a cost check): host things a moving hull comes over are found near its outline,
// not by looking at every host place in the box round the turned hull. A 30x30 ship turns in place over a field of
// anchored posts (one each tile round it, none under it). The same posts are run over as with the whole-box scan, and
// the places with things on them that are looked at each tick drop well under the box's.

/world
	maxx = 100
	maxy = 100
	turf = /turf/space
	fps = 20

/turf/space
/turf/shipfloor

/obj/var/anchored = 0 // As SS13 code has it
/obj/post
	anchored = 1

/datum/od_grid/scan
	var/list/run = list()

/datum/od_grid/scan/run_over(atom/movable/M, speed)
	run[M] = TRUE

/proc/part(list/stats, name)
	for(var/line in stats["parts"])
		var/list/p = splittext(line, " ")
		if(p[1] == name)
			return text2num(p[3])
	return 0

/proc/regress_run()
	for(var/turf/T in block(locate(35, 35, 1), locate(64, 64, 1)))
		new /turf/shipfloor(T)
	for(var/turf/T in block(locate(20, 20, 1), locate(79, 79, 1)))
		if(T.x < 35 || T.x > 64 || T.y < 35 || T.y > 64)
			new /obj/post(T)
	var/datum/od_grid/scan/G = new(locate(35, 35, 1), locate(64, 64, 1))
	G.undock()
	G.collide = FALSE
	G.damping = 0
	sleep(world.tick_lag)
	__od_grid_stats("on")
	G.set_velocity(0, 0, 15) // 3 s: 45 degrees
	sleep(world.tick_lag * 60)
	G.set_velocity()
	var/list/stats = __od_grid_stats("get")
	__od_grid_stats("off")
	var/ticks = part(stats, "flight.bump")
	var/busy = part(stats, "bump.busy_cells")
	regress_log("ticks", ticks >= 55)
	regress_log("posts run over", length(G.run))
	regress_log("busy places a tick under 700", ticks && busy / ticks < 700)
	var/under = 0
	for(var/obj/post/P in world)
		var/turf/S = G.get_ship_turf(P.loc)
		if(S)
			under++
	world.log << "BUMPSCAN under [under] angle [G.angle] ticks [ticks] cells [part(stats, "bump.cells")] busy [busy] per tick [ticks ? busy / ticks : 0] run [length(G.run)]"
