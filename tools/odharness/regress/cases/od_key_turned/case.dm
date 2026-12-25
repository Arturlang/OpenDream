// OpenDream only (golden by hand): a game that turns the movement keys of somebody on a turned ship itself says so with
// od_key_turned(). Its dirs are then taken as they are. The ship is turned a quarter, so the key that led on board (north
// outside) has the same number as another way on board: without the word from the game that one was turned again.

/world
	maxx = 30
	maxy = 30
	maxz = 1
	turf = /turf/space
	fps = 20

/turf/space
/turf/deck

/mob/walker
	density = 1

/proc/walk_once(mob/M, dir, said)
	if(said)
		od_key_turned(M)
	var/turf/T = get_step(M, dir)
	var/d = od_step_dir(M, dir)
	var/x = M.x
	var/y = M.y
	var/z = M.z
	M.Move(T, d)
	var/where = M.z == z ? "[M.x - x],[M.y - y]" : (M.z > 1 ? "on board" : "off")
	return "[where] facing [M.dir]"

/proc/walk_in(datum/od_grid/ship, said)
	var/mob/walker/M = new(locate(15, 11, 1))
	var/list/out = list(walk_once(M, NORTH, said))
	sleep(1)
	// On going north outside is east on this ship
	out += walk_once(M, EAST, said)
	sleep(1)
	// Then the player turns off to the side, which is north on the ship
	out += walk_once(M, NORTH, said)
	del(M)
	return jointext(out, "; ")

/proc/regress_run()
	for(var/turf/T in block(locate(12, 12, 1), locate(18, 18, 1)))
		new /turf/deck(T)
	var/datum/od_grid/ship = new(locate(12, 12, 1), locate(18, 18, 1))
	ship.undock()
	ship.place(15, 15, 90)
	regress_log("game turns the keys", walk_in(ship, 1))
	sleep(5)
	regress_log("engine alone", walk_in(ship, 0))
