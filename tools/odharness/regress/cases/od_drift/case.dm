// OpenDream only (PHYS-2, golden by hand): space drift not tied to tiles. od_drift(M, vx, vy) moves M between tiles
// each tick; loc is the tile it goes to (od_drift_step -> Move: Entered once a tile); a dense turf stops it at its
// loc's centre (Bump once); od_drift_stop() ends it at its loc's centre; a new velocity turns it; a move by other code
// goes on from the new tile; od_drift_step() returning 0 stops it. fps 20 as /tg/.

/world
	maxx = 40
	maxy = 40
	fps = 20

/turf/space
	var/entered = 0

/turf/space/Entered(atom/movable/M)
	entered++

/turf/wall
	density = 1

/obj/body
	density = 1
	var/bumps = 0
	var/refuse = 0

/obj/body/Bump(atom/A)
	bumps++

/obj/body/od_drift_step(turf/T, Dir)
	if(refuse)
		return 0
	return ..()

/obj/body/var/ends = 0
/obj/body/var/stop_in_blocked = 0

/obj/body/od_drift_ended()
	ends++

/obj/body/od_drift_blocked(turf/T, Dir)
	. = ..()
	if(. && stop_in_blocked)
		od_drift_stop(src)

/world/turf = /turf/space

/proc/r2(v)
	return round(v, 0.01)

// Place in tiles: loc plus the offset from od_drift_info
/proc/place(atom/movable/M)
	var/list/i = od_drift_info(M)
	if(!i)
		return "[M.x],[M.y] still"
	return "[r2(M.x + i[3])],[r2(M.y + i[4])] loc [M.x],[M.y]"

/proc/entered_sum(x0, y0, x1, y1)
	var/n = 0
	for(var/turf/space/T in block(locate(x0, y0, 1), locate(x1, y1, 1)))
		n += T.entered
		T.entered = 0
	return n

/proc/regress_run()
	// East at 2 t/s for 1 s (20 ticks): 2 tiles on, loc the tile ahead, one Entered a tile
	var/obj/body/A = new(locate(5, 5, 1))
	entered_sum(1, 1, 40, 40)
	regress_log("start", "[od_drift(A, 2, 0)] [place(A)]")
	sleep(world.tick_lag * 10)
	regress_log("half second", place(A))
	sleep(world.tick_lag * 10)
	regress_log("one second", "[place(A)] entered [entered_sum(1, 1, 40, 40)]")

	// Turned back west: loc goes back to the tile behind it
	od_drift(A, -2, 0)
	sleep(world.tick_lag * 5)
	regress_log("turned", place(A))
	od_drift_stop(A)
	sleep(world.tick_lag * 10)
	regress_log("stopped", "[place(A)] info [isnull(od_drift_info(A))]")

	// At 30 degrees from north (tg angle), 3 t/s for 1 s
	var/obj/body/B = new(locate(5, 15, 1))
	od_drift(B, 3 * sin(30), 3 * cos(30))
	sleep(world.tick_lag * 16)
	regress_log("angle 30", place(B))
	od_drift_stop(B)

	// A wall at x 12: stops at 11, Bump once, then it ends
	new /turf/wall(locate(12, 25, 1))
	var/obj/body/C = new(locate(8, 25, 1))
	od_drift(C, 4, 0)
	sleep(world.tick_lag * 30)
	regress_log("wall", "[place(C)] bumps [C.bumps]")

	// The same at 20 t/s (tg's top speed, a tile a tick): it stops against the wall, not a tile short
	new /turf/wall(locate(18, 28, 1))
	var/obj/body/C2 = new(locate(3, 28, 1))
	od_drift(C2, 20, 0)
	sleep(world.tick_lag * 25)
	regress_log("wall fast", "[place(C2)] bumps [C2.bumps]")

	// Off a walk (glide_size 8, a step each 4 ticks) into a 20 t/s drift in the same tick, a wall at 28: stops at 27
	new /turf/wall(locate(28, 30, 1))
	var/obj/body/W = new(locate(8, 30, 1))
	W.glide_size = 8
	for(var/i in 1 to 3)
		step(W, EAST)
		sleep(world.tick_lag * 4)
	step(W, EAST)
	od_drift(W, 20, 0)
	sleep(world.tick_lag * 30)
	regress_log("walk off fast", "[place(W)] bumps [W.bumps]")

	// Moved by other code: on from the new tile at the same velocity
	var/obj/body/D = new(locate(5, 32, 1))
	od_drift(D, 2, 0)
	sleep(world.tick_lag * 5)
	D.loc = locate(20, 35, 1)
	sleep(world.tick_lag * 10)
	regress_log("moved", place(D))
	od_drift_stop(D)

	// The step refused: it stops at its loc's centre
	var/obj/body/E = new(locate(25, 5, 1))
	E.refuse = 1
	od_drift(E, 2, 0)
	sleep(world.tick_lag * 20)
	regress_log("refused", "[place(E)]")

	// MOVE-28: at rest between tiles, a dense obj comes into the tile its edge is over: it stays where it stopped (the
	// user: "you being slowly pushed to the center of the tile for no reason"; it slid back at 2 tiles a second)
	var/obj/body/R = new(locate(25, 21, 1))
	od_drift(R, 2, 0)
	sleep(world.tick_lag * 2)
	od_drift_stop(R)
	sleep(world.tick_lag * 3)
	var/obj/body/Q = new(locate(29, 21, 1))
	Q.loc = locate(26, 21, 1)
	sleep(world.tick_lag * 12)
	regress_log("rest, obj comes beside", place(R))

	// At rest between tiles: a wall made in the tile its edge is over: it stays too (the old rule, server cvar
	// opendream.drift_rest_slide, slid it back to its tile's centre)
	var/obj/body/G = new(locate(25, 15, 1))
	od_drift(G, 2, 0)
	sleep(world.tick_lag * 2)
	od_drift_stop(G)
	sleep(world.tick_lag * 3)
	regress_log("rest", place(G))
	new /turf/wall(locate(26, 15, 1))
	sleep(world.tick_lag * 12)
	regress_log("rest, wall beside", place(G))

	// At rest, then a step: the rest ends (no offset)
	var/obj/body/H = new(locate(25, 18, 1))
	od_drift(H, 0, 2)
	sleep(world.tick_lag * 2)
	od_drift_stop(H)
	sleep(world.tick_lag * 6)
	regress_log("rest 2", place(H))
	step(H, EAST)
	regress_log("rest, stepped", place(H))

	// Into a container: it ends
	var/obj/body/F = new(locate(25, 10, 1))
	var/obj/box = new(locate(30, 10, 1))
	od_drift(F, 2, 0)
	sleep(world.tick_lag * 3)
	F.loc = box
	sleep(world.tick_lag * 2)
	regress_log("contained", "[isnull(od_drift_info(F))] [od_drift(F, 1, 0)]")
	regress_log("ended hook", "stop [A.ends] wall [C.ends] contained [F.ends]")

	// A step by other code while drifting (glide_size 8: 5 t/s): no jump; the step glides on top of the drift
	var/obj/body/S = new(locate(5, 38, 1))
	S.glide_size = 8
	od_drift(S, 2, 0)
	sleep(world.tick_lag * 3)
	step(S, NORTH)
	regress_log("step in drift", place(S))
	sleep(world.tick_lag * 2)
	regress_log("step in drift, 2 ticks", place(S))
	sleep(world.tick_lag * 4)
	regress_log("step in drift, 6 ticks", place(S))
	od_drift_stop(S)

	// The same, stopped at once: it halts at the step's end (on its new tile), then the drift ends
	var/obj/body/S2 = new(locate(10, 38, 1))
	S2.glide_size = 8
	od_drift(S2, 2, 0)
	sleep(world.tick_lag * 3)
	step(S2, NORTH)
	od_drift_stop(S2)
	sleep(world.tick_lag * 8)
	regress_log("step then stop", "[place(S2)] ends [S2.ends]")

	// A stop asked for in od_drift_blocked: it still goes on against the block
	new /turf/wall(locate(14, 36, 1))
	var/obj/body/K = new(locate(10, 36, 1))
	K.stop_in_blocked = 1
	od_drift(K, 4, 0)
	sleep(world.tick_lag * 25)
	regress_log("stop in blocked", "[place(K)] bumps [K.bumps] ends [K.ends]")
