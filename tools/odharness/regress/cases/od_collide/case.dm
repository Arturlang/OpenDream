// OpenDream only: collision of a flying /datum/od_grid (stage 6). Golden written by hand: BYOND has no such type.
// A 3x3 ship hits a wall of dense turfs flat (on_collide once for each wall tile it hits, with speed, energy, turfs and
// normal; after_collide with the velocity change; it bounces at a tenth and is never in the wall), breaks through
// breakable wall tiles (on_collide returns TRUE: it goes on at half speed), stops at a dense anchored obj but not at a
// loose one or with collide_objs off, hits a ship docked on the host, swaps velocity with another flying ship (equal
// mass, restitution 1, no friction), and with collide off flies through the wall.

/world
	maxx = 40
	maxy = 40

/turf/wall
	density = 1
/turf/wall/breakable
/turf/hull
/obj/var/anchored = 0 // As SS13 code has it (not built in)
/obj/block
	density = 1
	anchored = 1
/obj/loose
	density = 1

/datum/od_grid/test
	var/list/hits = list()
	var/list/after = list()

/datum/od_grid/test/on_collide(datum/od_impact/I)
	hits += I
	if(I.kind == "turf" && istype(I.other, /turf/wall/breakable) && I.speed > 6)
		new /turf(I.other) // world.turf
		return TRUE

/datum/od_grid/test/after_collide(datum/od_impact/I)
	after += I

/proc/near(a, b, tol)
	return abs(a - b) <= tol ? "ok" : "[a] not [b]"

/proc/make_ship(x, y)
	for(var/turf/T in block(locate(x, y, 1), locate(x + 2, y + 2, 1)))
		new /turf/hull(T)
	var/datum/od_grid/test/G = new(locate(x, y, 1), locate(x + 2, y + 2, 1))
	G.undock()
	G.damping = 0
	return G

/proc/fly(datum/od_grid/test/G, x, y, vx, vy, ticks)
	G.hits.Cut()
	G.after.Cut()
	G.place(x, y, 0)
	G.set_velocity(vx, vy, 0)
	sleep(ticks)

/proc/regress_run()
	for(var/y = 1 to 40)
		new /turf/wall(locate(30, y, 1))
	for(var/y = 19 to 21)
		new /turf/wall/breakable(locate(30, y, 1))
	var/datum/od_grid/test/G = make_ship(2, 2)
	regress_log("mass", G.mass)

	// Flat hit at 5 tiles a second: three wall tiles, one call each
	fly(G, 25, 10, 5, 0, 15)
	regress_log("flat calls", "[length(G.hits)] [length(G.after)]")
	var/list/xs = list()
	for(var/datum/od_impact/I in G.hits)
		xs += "[I.other_turf.x],[I.other_turf.y]"
	regress_log("flat turfs", jointext(xs, " "))
	var/datum/od_impact/I = G.hits[1]
	regress_log("flat impact", "[I.kind] [I.grid == G] [I.other == I.other_turf] [I.our_turf.x - G.turfs[1]:x] [I.our_turf.z == G.ship_z] [near(I.speed, 5, 0.01)] [near(I.energy, 0.5 * 7200 * 25, 10)] [I.normal_x] [I.normal_y] [I.mass] [I.other_mass] [I.other_grid]")
	I = G.after[1]
	regress_log("flat after", "[near(I.dv_x, -5.5, 0.05)] [near(I.dv_y, 0, 0.02)]")
	regress_log("flat bounce", "[near(G.vel_x, -0.5, 0.02)] [G.x + 1.5 <= 29.51]")

	// Breakable tiles at more than 6 tiles a second: through at half speed, the tiles are world.turf now
	fly(G, 25, 20, 8, 0, 15)
	regress_log("break", "[G.x > 31] [near(G.vel_x, 4, 0.01)] [length(G.hits)] [locate(30, 20, 1):type]")
	G.set_velocity()

	// A dense anchored obj stops it; a loose dense one does not; collide_objs off: neither
	new /obj/block(locate(15, 30, 1))
	new /obj/loose(locate(22, 30, 1))
	fly(G, 15, 26, 0, 4, 10)
	I = length(G.hits) ? G.hits[1] : null
	regress_log("anchored obj", "[G.y + 1.5 <= 29.51] [I && I.kind] [I && istype(I.other, /obj/block)] [I && I.other_turf.x],[I && I.other_turf.y]")
	fly(G, 22, 26, 0, 4, 13)
	regress_log("loose obj", "[G.y > 30] [length(G.hits)]")
	G.collide_objs = FALSE
	fly(G, 15, 26, 0, 4, 13)
	regress_log("collide_objs off", "[G.y > 30] [length(G.hits)]")
	G.collide_objs = TRUE

	// A ship docked on the host: all its turfs stop the flying one
	for(var/turf/T in block(locate(10, 35, 1), locate(12, 37, 1)))
		new /turf/hull(T)
	var/datum/od_grid/D = new(locate(10, 35, 1), locate(12, 37, 1))
	fly(G, 6, 36, 3, 0, 15)
	I = length(G.hits) ? G.hits[1] : null
	regress_log("docked ship", "[G.x + 1.5 <= 9.51] [I && I.kind] [I && I.other_grid == D] [D.docked]")

	// Two flying ships, equal mass, restitution 1, no friction: the velocities swap
	var/datum/od_grid/test/B = make_ship(2, 6)
	for(var/datum/od_grid/S in list(G, B))
		S.restitution = 1
		S.friction = 0
	B.place(16, 15, 0)
	fly(G, 10, 15, 2, 0, 20)
	I = length(G.hits) ? G.hits[1] : null
	regress_log("ships", "[near(G.vel_x, 0, 0.05)] [near(B.vel_x, 2, 0.05)] [I && I.kind] [I && I.other == B] [I && I.other_mass] [length(B.hits)]")
	B.set_velocity()
	B.place(16, 5, 0)

	// collide off: through the wall
	G.collide = FALSE
	fly(G, 25, 10, 5, 0, 15)
	regress_log("collide off", "[G.x > 31] [length(G.hits)]")
	G.set_velocity()
	regress_log("set mass", "[G.mass]")
	try
		G.mass = 3
		regress_log("set mass", "allowed")
	catch(var/exception/e)
		regress_log("set mass", "error")
