// OpenDream only (PHYS-2, zero-g walks, golden by hand): what a game needs to move a mob with no gravity by drift
// bodies. od_drift_stop(M, 1) goes on to its loc's centre and halts there (a walk into gravity goes on as tiles); a
// slower velocity the same way goes on at the old speed to its loc's centre first (a walk let go into a drift, as a
// step's glide); a stop against a wall keeps the place across the way of motion (no slide sideways). fps 20 as /tg/.

/world
	maxx = 40
	maxy = 40
	fps = 20

/turf/space

/turf/wall
	density = 1

/obj/body
	density = 1

/// The game stops it at its step into a new tile (as tg's stop rule at each tile)
/obj/body/stopper/od_drift_step(turf/T, Dir)
	. = ..()
	od_drift_stop(src)

/world/turf = /turf/space

/proc/r2(v)
	return round(v, 0.01)

/proc/place(atom/movable/M)
	var/list/i = od_drift_info(M)
	if(!i)
		return "[M.x],[M.y] still"
	return "[r2(M.x + i[3])],[r2(M.y + i[4])] loc [M.x],[M.y] v [r2(i[1])],[r2(i[2])]"

/proc/regress_run()
	// East at 4 t/s for 4 ticks (5.8, loc 6), then a stop to the centre: on at 4 t/s to 6, halts there (a plain stop
	// runs on to 6.2)
	var/obj/body/A = new(locate(5, 5, 1))
	od_drift(A, 4, 0)
	sleep(world.tick_lag * 4)
	regress_log("walk", place(A))
	od_drift_stop(A, 1)
	sleep(world.tick_lag)
	regress_log("centre, a tick", place(A))
	sleep(world.tick_lag * 6)
	regress_log("centre, stopped", place(A))

	// The same, then 1 t/s the same way: on at 4 t/s to 6 (2 ticks), then 1 t/s
	var/obj/body/B = new(locate(5, 10, 1))
	od_drift(B, 4, 0)
	sleep(world.tick_lag * 3)
	od_drift(B, 1, 0)
	sleep(world.tick_lag * 2)
	regress_log("slower, 2 ticks", place(B))
	sleep(world.tick_lag * 2)
	regress_log("slower, 4 ticks", place(B))
	od_drift_stop(B)

	// A slower velocity another way turns at once (no carry on)
	var/obj/body/C = new(locate(5, 15, 1))
	od_drift(C, 4, 0)
	sleep(world.tick_lag * 3)
	od_drift(C, 0, 1)
	sleep(world.tick_lag * 2)
	regress_log("turned slower", place(C))
	od_drift_stop(C)

	// At rest 0.4 north of its centre, then east to a wall at 23: stops at 22 with the 0.4 kept
	new /turf/wall(locate(23, 20, 1))
	var/obj/body/D = new(locate(20, 20, 1))
	od_drift(D, 0, 2)
	sleep(world.tick_lag * 2)
	od_drift_stop(D)
	sleep(world.tick_lag * 4)
	regress_log("rest north", place(D))
	od_drift(D, 4, 0)
	sleep(world.tick_lag * 20)
	regress_log("wall, across kept", place(D))

	// Into a wall at an angle: it stops against the wall and isn't centred along it
	new /turf/wall(locate(23, 25, 1))
	var/obj/body/E = new(locate(20, 25, 1))
	od_drift(E, 4, 0.2)
	sleep(world.tick_lag * 20)
	regress_log("wall, angle", place(E))
	// A slow drift with no key stops right at the wall. Moving along the wall or away from it has to work on the next
	// tick.
	for(var/away in 0 to 1)
		new /turf/wall(locate(23, 32 + away * 4, 1))
		var/obj/body/K = new(locate(21, 32 + away * 4, 1))
		od_drift(K, 0, 6)
		sleep(world.tick_lag)
		od_drift_stop(K)
		sleep(world.tick_lag * 6)
		od_drift(K, 2, 0)
		var/ticks = 0
		var/list/at = od_drift_info(K)
		while(ticks++ < 40 && K.x + at[3] < 21.999)
			sleep(world.tick_lag)
			at = od_drift_info(K) || list(0, 0, 0, 0)
		regress_log("touches a wall", place(K))
		od_drift(K, away ? -4 : 0, away ? 0 : 4)
		sleep(world.tick_lag)
		regress_log(away ? "then away, a tick" : "then along, a tick", place(K))
		od_drift_stop(K)
	// Again from there, off its row: both axes pass the tile's centre in one tick, only the wall's is shut
	new /turf/wall(locate(23, 26, 1))
	od_drift(E, 4, 2)
	sleep(world.tick_lag * 6)
	regress_log("wall, angle again", place(E))

	// Stopped by the game in its step into 6 (at 5.6): it runs on two ticks (to 6) as any stop where it is. It halted
	// at 5.6 (taken for a step by other code), the client a little ahead stepped back (tg jetpack let go)
	var/obj/body/stopper/S = new(locate(5, 35, 1))
	od_drift(S, 4, 0)
	sleep(world.tick_lag * 12)
	regress_log("stopped in its step", place(S))

	// 8 t/s for 3 ticks (6.2, past its centre 6), then 2 t/s the same way: on at 8 t/s for two ticks (to 7.0, what the
	// client may have drawn), then 2 t/s. It went on at 2 t/s at once (6.4): the client, ahead, stepped back at a stop
	var/obj/body/P = new(locate(5, 32, 1))
	od_drift(P, 8, 0)
	sleep(world.tick_lag * 3)
	od_drift(P, 2, 0)
	sleep(world.tick_lag * 2)
	regress_log("slower past centre, 2 ticks", place(P))
	sleep(world.tick_lag * 2)
	regress_log("slower past centre, 4 ticks", place(P))
	od_drift_stop(P)

	// PHYS-3, a walk with no momentum (Trail: drawn behind the server): od_drift_stop(M, 0, 1) halts it where it is in
	// that tick (a plain stop runs on two ticks), a slower speed the same way is taken at once (plain: carried on at the
	// old speed to its loc's centre)
	var/obj/body/T = new(locate(5, 38, 1))
	od_drift(T, 4, 0, 1)
	sleep(world.tick_lag * 4)
	od_drift_stop(T, 0, 1)
	sleep(world.tick_lag * 3)
	regress_log("trail, stop now", place(T))
	var/obj/body/U = new(locate(10, 38, 1))
	od_drift(U, 4, 0, 1)
	sleep(world.tick_lag * 3)
	od_drift(U, 1, 0, 1)
	sleep(world.tick_lag)
	regress_log("trail, slower at once", place(U))
	od_drift_stop(U, 0, 1)

	// PHYS-3: the body is a tile wide. At rest 0.4 north of its row, then east under a dense obj (x 30, y 31): the
	// offset is cut before it is over the obj (was: drawn over it, then slid back by the rest check). Then a rest
	// beside it with the offset toward it: cut too.
	new /obj/body(locate(30, 31, 1))
	var/obj/body/V = new(locate(26, 30, 1))
	od_drift(V, 0, 2)
	sleep(world.tick_lag * 2)
	od_drift_stop(V)
	sleep(world.tick_lag * 4)
	regress_log("side, rest north", place(V))
	od_drift(V, 4, 0)
	sleep(world.tick_lag * 18)
	regress_log("side, under the obj", place(V))
	od_drift_stop(V)

	// The same beside an obj the game lets it past (a thin window on another edge): the offset stays
	new /obj/body(locate(36, 31, 1))
	var/obj/body/thin/V2 = new(locate(32, 30, 1))
	od_drift(V2, 0, 2)
	sleep(world.tick_lag * 2)
	od_drift_stop(V2)
	sleep(world.tick_lag * 4)
	od_drift(V2, 4, 0)
	sleep(world.tick_lag * 18)
	regress_log("side, past a thin window", place(V2))
	od_drift_stop(V2)

	// A walk with no momentum (Trail) asks the tile ahead at contact (its front edge at the tile's edge), not up to
	// a tile before: a crate it bumps is pushed from too far
	new /obj/body(locate(10, 3, 1))
	var/obj/body/asker/W = new(locate(5, 3, 1))
	od_drift(W, 6.67, 0, 1)
	sleep(world.tick_lag * 20)
	regress_log("trail, asked at", W.asked_at)
	regress_log("trail, stopped at", place(W))

	// The same with momentum (not Trail, drawn ahead): the tiles ahead are looked at with od_drift_ahead (no Bump),
	// od_drift_blocked (the Bump) only at contact
	new /obj/body(locate(10, 7, 1))
	var/obj/body/asker/W2 = new(locate(5, 7, 1))
	od_drift(W2, 6.67, 0)
	sleep(world.tick_lag * 20)
	regress_log("drift, asked at", W2.asked_at)
	regress_log("drift, stopped at", place(W2))

	// Leaving a tile it shares with a dense obj (a thin window on the tile's edge): past the crossing its back half
	// is still over that tile, and it is not cut onto the next centre (a half-tile jump)
	var/obj/body/X = new(locate(5, 25, 1))
	new /obj/body(locate(5, 25, 1))
	od_drift(X, 2, 0, 1)
	sleep(world.tick_lag * 7)
	regress_log("leaving a shared tile", place(X))
	od_drift_stop(X, 0, 1)

	// A teleport of a drifting body (tg's dash: forceMove) goes on from the new tile, never back to the old path
	var/obj/body/Y = new(locate(3, 12, 1))
	od_drift(Y, 6, 0)
	sleep(world.tick_lag * 3)
	Y.loc = locate(Y.x, Y.y + 4, 1)
	sleep(world.tick_lag)
	regress_log("dash across, a tick", place(Y))
	sleep(world.tick_lag * 3)
	regress_log("dash across, 4 ticks", place(Y))
	od_drift_stop(Y)
	var/obj/body/Z = new(locate(12, 20, 1))
	od_drift(Z, 6, 0)
	sleep(world.tick_lag * 3)
	Z.loc = locate(Z.x - 5, Z.y, 1)
	sleep(world.tick_lag)
	regress_log("dash back, a tick", place(Z))
	od_drift_stop(Z)
	// Dashed and stopped in the same tick (tg: something to hold at the new place): it stays there, no run-on back
	var/obj/body/G = new(locate(12, 23, 1))
	od_drift(G, 6, 0)
	sleep(world.tick_lag * 3)
	G.loc = locate(G.x - 5, G.y, 1)
	od_drift_stop(G)
	sleep(world.tick_lag * 3)
	regress_log("dash then stop", place(G))
	// A tile a tick (tg's force cap) into a wall: stops at contact, never over the wall
	new /turf/wall(locate(11, 27, 1))
	var/obj/body/H = new(locate(5, 27, 1))
	od_drift(H, 20, 0)
	var/farthest = 0
	for(var/k in 1 to 10)
		sleep(world.tick_lag)
		var/list/hi = od_drift_info(H)
		farthest = max(farthest, H.x + (hi ? hi[3] : 0))
	regress_log("tile a tick into a wall, farthest", farthest)
	regress_log("tile a tick into a wall, rest", place(H))
	// The same, stopped by the game at its first step (tg: something to hold): its run-on ends at the last tile let in,
	// not in the wall the look-ahead saw
	new /turf/wall(locate(8, 29, 1))
	var/obj/body/stopper/S2 = new(locate(5, 29, 1))
	od_drift(S2, 20, 0)
	farthest = 0
	for(var/k in 1 to 10)
		sleep(world.tick_lag)
		var/list/si = od_drift_info(S2)
		farthest = max(farthest, S2.x + (si ? si[3] : 0))
	regress_log("stopped run-on before a wall, farthest", farthest)
	// Teleported in the tick it stepped and started drifting (its drift takes the step's glide)
	var/obj/body/F = new(locate(30, 5, 1))
	sleep(world.tick_lag)
	step(F, EAST)
	od_drift(F, 4, 0)
	F.loc = locate(30, 12, 1)
	sleep(world.tick_lag)
	regress_log("dash after a step, a tick", place(F))
	sleep(world.tick_lag * 2)
	regress_log("dash after a step, 3 ticks", place(F))
	od_drift_stop(F)

	// Stopped in a step's glide, then on: it goes on from its rest place, not from the step's glide again
	var/obj/body/J = new(locate(30, 20, 1))
	J.glide_size = 2
	step(J, EAST)
	sleep(world.tick_lag * 8)
	od_drift(J, 1, 0, 1)
	sleep(world.tick_lag)
	od_drift_stop(J, 0, 1)
	sleep(world.tick_lag * 5)
	regress_log("rest in a glide", place(J))
	od_drift(J, 1, 0, 1)
	sleep(world.tick_lag * 2)
	regress_log("on from there, 2 ticks", place(J))
	od_drift_stop(J, 0, 1)

/obj/body/thin/od_drift_ahead(turf/T, Dir)
	return FALSE

/obj/body/asker
	var/asked_at

/obj/body/asker/od_drift_blocked(turf/T, Dir)
	. = ..()
	if(. && isnull(asked_at))
		var/list/i = od_drift_info(src)
		asked_at = "[r2(x + i[3])]"
