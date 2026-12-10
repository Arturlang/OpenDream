// OpenDream only: docking of /datum/od_grid (shuttle grids, stage 4). Golden written by hand: BYOND has no such type.
// A 5x5 ship with a door on each side (a pinwheel: the layout is the same after a quarter turn) docks at a station
// door at 0, 90, 180 and 270 degrees. Checked: turf identity through make, undock, flight, dock and undock (refs,
// vars, contents, area, a list and a datum that hold a ship turf; the host turfs under it come back as the same
// objects); after each dock the host's locate() finds the ship turfs in the turned layout, get_step() crosses the
// seam, a mob walks in and out with the same proc order as on the station, view() sees across the seam and the
// ship's walls hide what is behind them; the fold turns dir, pixel and step offsets; hooks once each; can_dock()
// reasons and blockers; a dock with its final approach; host movables under the ship.

/turf/station
	name = "station"
/turf/station/wall
	name = "stationwall"
	opacity = 1
	density = 1
/turf/station/door
	name = "stationdoor"

/turf/ship
	name = "shipfloor"
	var/mark = 0
	var/datum/note/held
/turf/ship/wall
	name = "shipwall"
	opacity = 1
	density = 1
/turf/ship/door
	name = "shipdoor"

/area/ship

/datum/note
	var/text = ""

/obj/arrow
/obj/stepper
/obj/beacon
/obj/litter
/obj/crate
	density = 1

/obj/mat
	name = "mat"
/obj/mat/Crossed(atom/movable/A)
	walk_log += "Crossed [name]"
/obj/mat/Uncrossed(atom/movable/A)
	walk_log += "Uncrossed [name]"

var/list/walk_log = list()

/turf/Enter(atom/movable/A, atom/oldloc)
	if(ismob(A))
		walk_log += "Enter [name]"
	return ..()
/turf/Exit(atom/movable/A, atom/newloc)
	if(ismob(A))
		walk_log += "Exit [name]"
	return ..()
/turf/Entered(atom/movable/A, atom/oldloc)
	if(ismob(A))
		walk_log += "Entered [name]"
/turf/Exited(atom/movable/A, atom/newloc)
	if(ismob(A))
		walk_log += "Exited [name]"

/mob/walker
/mob/watcher

/datum/od_grid/test
	var/docks = 0
	var/undocks = 0
	var/list/rotates = list()

/datum/od_grid/test/on_dock()
	docks++
/datum/od_grid/test/on_undock()
	undocks++
/datum/od_grid/test/on_rotate(quarter_turns)
	rotates += quarter_turns

var/datum/od_grid/test/G
var/list/ports = list()
var/turf/host_port
var/obj/arrow/arrow
var/obj/stepper/stepper

/proc/t2(turf/T)
	return T ? "[T.x],[T.y],[T.z]" : "null"

/proc/build()
	world.maxx = 30
	world.maxy = 30
	// Station: floor x 1-9, y 10-20, a wall column at x 10 with a door at 10,15 (the host port, facing east)
	for(var/turf/T in block(locate(1, 10, 1), locate(9, 20, 1)))
		new /turf/station(T)
	for(var/y in 10 to 20)
		new /turf/station/wall(locate(10, y, 1))
	host_port = new /turf/station/door(locate(10, 15, 1))

	// Ship x 20-24, y 3-7: walls round, floor inside, a door on each side, each facing out (its dir)
	var/area/ship/A = new
	for(var/turf/T in block(locate(20, 3, 1), locate(24, 7, 1)))
		var/edge = T.x == 20 || T.x == 24 || T.y == 3 || T.y == 7
		var/turf/ship/S = edge ? new /turf/ship/wall(T) : new /turf/ship(T)
		S.mark = S.x * 100 + S.y
		A.contents += S
	var/list/door_places = list(list(20, 4, WEST), list(21, 7, NORTH), list(24, 6, EAST), list(23, 3, SOUTH))
	for(var/list/P in door_places)
		var/turf/ship/door/D = new(locate(P[1], P[2], 1))
		D.mark = D.x * 100 + D.y
		D.dir = P[3]
		A.contents += D
		ports += D

	arrow = new(locate(22, 5, 1))
	arrow.dir = NORTH
	arrow.pixel_x = 4
	arrow.pixel_w = 2
	stepper = new(locate(21, 5, 1))
	stepper.step_x = 8

/proc/port_facing(dir)
	for(var/turf/ship/door/D in ports)
		if(D.dir == dir)
			return D

// Expected host place of each ship turf for a dock of port P (its ship frame place now) at quarter turns q
/proc/layout_ok(list/frame, turf/P, q, list/places)
	var/bad = 0
	var/px = places[P][1]
	var/py = places[P][2]
	for(var/turf/T in frame)
		var/dx = places[T][1] - px
		var/dy = places[T][2] - py
		for(var/i in 1 to q)
			var/old = dx
			dx = -dy
			dy = old
		if(locate(11 + dx, 15 + dy, 1) != T || T.x != 11 + dx || T.y != 15 + dy || T.z != 1)
			bad++
	return bad

/proc/walk_events(mob/M, list/dirs)
	walk_log = list()
	for(var/d in dirs)
		if(!step(M, d))
			walk_log += "blocked"
	return jointext(walk_log, ",")

// Turf names to one word, to compare the order of procs of two walks
/proc/norm(s)
	s = replacetext(s, "stationdoor", "T")
	s = replacetext(s, "shipdoor", "T")
	return replacetext(s, "station", "T")

/proc/view_line(mob/S, list/places)
	var/list/seen = view(7, S)
	var/list/out = list()
	for(var/list/P in places)
		out += (locate(P[1], P[2], 1) in seen) ? "1" : "0"
	return jointext(out, " ")

/proc/dock_checks(q)
	// The port that faces west after a dock of q quarter turns counterclockwise faces this way now
	var/turf/ship/door/P = port_facing(turn(WEST, -q * 90))
	var/list/frame = G.turfs
	var/list/places = list()
	for(var/turf/T in frame)
		places[T] = list(T.x, T.y)

	// A host turf under the ship's middle: it waits off the map while docked
	var/turf/under = locate(13, 16, 1)
	under.name = "under[q]"

	// Before the dock the ship floats undocked at the door, lined up (SHUTTLE-7, sight in world space): the station
	// sees the ship's turfs there, not the host turfs under them (covered), and not past the ship's far wall
	var/mob/watcher/S0 = new(locate(9, 15, 1))
	var/list/seen0 = view(7, S0)
	var/list/ship_seen = list()
	for(var/list/P0 in list(list(12, 15), list(15, 15), list(16, 15)))
		var/turf/ST = G.get_ship_turf(locate(P0[1], P0[2], 1))
		ship_seen += ST ? ((ST in seen0) ? "1" : "0") : "-"
	regress_log("q[q] view before", "[view_line(S0, list(list(12, 15), list(15, 15), list(16, 15)))] ship [jointext(ship_seen, " ")]")
	del S0

	// From far away, turned, at speed
	G.place(26, 26, 37)
	G.set_velocity(3, 1, 10)
	var/list/rot_before = G.rotates.Copy()
	var/docks_before = G.docks
	regress_log("q[q] dock", G.dock(P, P.dir, host_port, EAST, TRUE))
	regress_log("q[q] state", "[G.docked] [G.ship_z] [G.x] [G.y] [G.angle] [G.speed] [G.docked_to == host_port]")
	regress_log("q[q] hooks", "[G.docks - docks_before] [jointext(G.rotates - rot_before, " ")]")
	regress_log("q[q] layout bad", layout_ok(frame, P, q, places))
	regress_log("q[q] port", "[t2(P)] [P.dir] [locate(11, 15, 1) == P]")
	regress_log("q[q] under", "[locate(13, 16, 1) == under] [under.z == 1] [under.name]")

	// get_step across the seam
	regress_log("q[q] get_step", "[get_step(host_port, EAST) == P] [get_step(P, WEST) == host_port]")

	// A mob walks in and out. The same walk on the station gives the order to match.
	var/obj/mat/station_mat = new(locate(8, 12, 1))
	var/mob/walker/W = new(locate(6, 12, 1))
	var/station_walk = walk_events(W, list(EAST, EAST, WEST, WEST))
	del station_mat
	var/obj/mat/ship_mat = new(P)
	W.loc = locate(9, 15, 1)
	var/seam_walk = walk_events(W, list(EAST, EAST, WEST, WEST))
	regress_log("q[q] walk", seam_walk)
	regress_log("q[q] walk order", norm(seam_walk) == norm(station_walk) ? "same" : station_walk)
	W.loc = locate(9, 15, 1)
	walk_events(W, list(EAST, EAST, EAST))
	regress_log("q[q] walk in", "[t2(W.loc)] [W.loc:mark] [W.loc.loc.type]")
	del W
	del ship_mat

	// view() across the seam: the station sees into the ship through the doors, not through the ship's walls
	var/mob/watcher/S = new(locate(9, 15, 1))
	var/obj/beacon/B = new(locate(13, 15, 1))
	var/list/seen = view(7, S)
	regress_log("q[q] view in", "[view_line(S, list(list(12, 15), list(15, 15), list(16, 15)))] [(B in seen) ? 1 : 0]")
	var/mob/watcher/I = new(locate(13, 15, 1))
	seen = view(7, I)
	regress_log("q[q] view out", "[view_line(I, list(list(8, 15), list(13, 18), list(13, 19)))] [(S in seen) ? 1 : 0]")
	seen = range(2, host_port)
	regress_log("q[q] range", "[(P in seen) ? 1 : 0] [(locate(12, 15, 1) in seen) ? 1 : 0]")
	seen = oview(7, S)
	regress_log("q[q] oview", "[(B in seen) ? 1 : 0] [(S in seen) ? 1 : 0]")
	del S
	del I
	del B

	var/undocks_before = G.undocks
	regress_log("q[q] undock", G.undock())
	regress_log("q[q] after undock", "[G.docked] [G.x] [G.y] [G.angle] [G.speed] [G.undocks - undocks_before] [locate(13, 16, 1) == under] [under.name] [t2(under)]")
	regress_log("q[q] ship frame", "[t2(P)] [P.dir] [locate(P.x, P.y, G.ship_z) == P]")

/proc/regress_run()
	build()
	var/turf/ship/C = locate(22, 5, 1) // The ship's middle
	var/datum/note/N = new
	N.text = "kept"
	C.held = N
	var/list/holder = list(C)
	var/c_ref = "\ref[C]"

	G = new(locate(20, 3, 1), locate(24, 7, 1))
	regress_log("made", "[G.docked] [G.ship_z] [G.x] [G.y] [length(G.turfs)] [world.maxz]")
	regress_log("made in place", "[locate(22, 5, 1) == C] [arrow.loc == C]")

	regress_log("undock", G.undock())
	regress_log("flying", "[G.docked] [G.ship_z] [G.host_z] [G.x] [G.y] [G.angle] [world.maxz]")
	var/same_ref = "\ref[C]" == c_ref
	regress_log("identity", "[locate(22, 5, G.ship_z) == C] [same_ref] [holder[1] == C] [(C in holder) ? 1 : 0] [C.held == N] [C.held.text] [C.mark]")
	regress_log("identity place", "[t2(C)] [C.loc.type] [arrow.loc == C] [(arrow in C.contents) ? 1 : 0]")
	regress_log("host left", "[locate(22, 5, 1):type] [locate(22, 5, 1):loc:type]")

	// Flight: the turfs stay the same objects
	G.set_velocity(0, 2, 0)
	sleep(5)
	G.place(G.x, G.y, 30)
	regress_log("in flight", "[locate(22, 5, G.ship_z) == C] [t2(C)] [arrow.loc == C]")

	// can_dock: the west door (facing west) to the station door (facing east): q 0, the door at 11,15
	var/turf/ship/door/P = port_facing(WEST)
	var/list/b = G.turfs
	var/cx = 0
	var/cy = 0
	for(var/turf/T in b)
		cx += T.x
		cy += T.y
	cx /= length(b)
	cy /= length(b)
	var/rx = P.x - cx // Port from the pivot, ship frame
	var/ry = P.y - cy
	G.place(13 - rx, 15 - ry, 0)
	regress_log("too far", "[G.can_dock(P, WEST, host_port, EAST)] [G.dock_reason]")
	G.place(11.15 - rx, 15 - ry, 0)
	regress_log("lined up", "[G.can_dock(P, WEST, host_port, EAST)] [G.dock_reason] [length(G.dock_blockers)]")
	G.place(11 - (rx * cos(30) - ry * sin(30)), 15 - (rx * sin(30) + ry * cos(30)), 30)
	regress_log("too turned", "[G.can_dock(P, WEST, host_port, EAST)] [G.dock_reason]")
	G.place(11 - rx, 15 - ry, 0)
	G.set_velocity(3, 0, 0)
	regress_log("too fast", "[G.can_dock(P, WEST, host_port, EAST)] [G.dock_reason]")
	G.set_velocity(0, 0, 0)
	var/obj/crate/K = new(locate(14, 17, 1))
	var/turf/station/F = new(locate(12, 18, 1))
	regress_log("blocked", "[G.can_dock(P, WEST, host_port, EAST)] [G.dock_reason] [length(G.dock_blockers)] [(K in G.dock_blockers) != null] [(F in G.dock_blockers) != null]")
	regress_log("blocked dock", "[G.dock(P, WEST, host_port, EAST)] [G.docking] [G.dock_reason]")
	del K
	new /turf(locate(12, 18, 1))
	regress_log("bad port", "[G.can_dock(host_port, WEST, P, EAST)] [G.dock_reason]")

	// A dock with its final approach. Litter on a host turf under the ship stays where it is, on the ship turf.
	var/obj/litter/L = new(locate(14, 15, 1))
	G.place(11.1 - rx, 15.1 - ry, 0)
	regress_log("dock", "[G.dock(P, WEST, host_port, EAST)] [G.docking] [G.docked]")
	G.set_input(1)
	G.place(1, 1, 0) // Cancels the approach
	regress_log("cancel", "[G.docking] [G.docked] [G.x] [G.y]")
	G.set_input()
	G.place(11.1 - rx, 15.1 - ry, 0)
	G.dock(P, WEST, host_port, EAST)
	G.set_input(1) // Ignored in the approach
	sleep(10)
	regress_log("docked", "[G.docking] [G.docked] [G.x] [G.y] [G.angle] [G.docks] [locate(11, 15, 1) == P]")
	regress_log("litter", "[t2(L)] [istype(L.loc, /turf/ship)] [L.loc == locate(14, 15, 1)]")
	G.set_input(1)
	G.place(1, 1, 0)
	sleep(2)
	regress_log("docked input", "[G.x] [G.y] [G.docked]")
	G.undock()
	regress_log("litter left", "[L.z == G.ship_z] [L.loc.type]")
	del L

	for(var/q in 0 to 3)
		dock_checks(q)

	// The fold of a 90 degree dock turned the atoms on board, and stays after undock
	arrow.dir = NORTH
	arrow.pixel_x = 4
	arrow.pixel_y = 0
	arrow.pixel_w = 2
	arrow.pixel_z = 0
	stepper.step_x = 8
	stepper.step_y = 0
	stepper.bound_x = 4
	stepper.bound_y = 2
	stepper.bound_width = 16
	stepper.bound_height = 8
	G.place(26, 26, 0)
	var/turf/ship/door/Q = port_facing(NORTH)
	G.dock(Q, NORTH, host_port, EAST, TRUE)
	regress_log("q1 arrow", "[arrow.dir] [arrow.pixel_x] [arrow.pixel_y] [arrow.pixel_w] [arrow.pixel_z]")
	regress_log("q1 stepper", "[stepper.step_x] [stepper.step_y] [stepper.bound_x] [stepper.bound_y] [stepper.bound_width] [stepper.bound_height]")
	G.undock()
	regress_log("q1 after", "[arrow.dir] [arrow.pixel_x] [arrow.pixel_y] [G.angle]")
	regress_log("hooks total", "[G.docks] [G.undocks] [jointext(G.rotates, " ")]")

	// Read-only
	try
		G.docked = 1
		regress_log("set docked", "allowed")
	catch(var/exception/e)
		regress_log("set docked", "error")

	// del of a docked ship: its turfs stay
	G.place(26, 26, 0)
	var/turf/ship/door/D = port_facing(WEST)
	G.dock(D, WEST, host_port, EAST, TRUE)

	// A second ship may not dock over a docked one, not even by force
	var/datum/od_grid/G2 = new(locate(25, 25, 1), locate(26, 26, 1))
	G2.undock()
	regress_log("over docked ship", "[G2.dock(locate(25, 25, G2.ship_z), WEST, host_port, EAST, TRUE)] [G2.dock_reason] [G2.docked]")
	del G2
	del G
	regress_log("del docked", "[locate(11, 15, 1) == D] [D.z] [arrow.z]")
