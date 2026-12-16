// PERF-19: PVS churn at the view edge and big enters. Level 1: 72x72, an obj on every turf; level 2: three objs on
// every turf. The player starts at 34,36,1: pacing east, a chunk's centre (PVS chunks are 16 tiles)
// comes within the full-send distance and goes out again.
//   pace N: steps east N tiles and back, again and again (1 tile a tick), until halt
//   halt: stops
//   zgo Z: to 34,36,Z (all of that level's near objs enter at once)
//   renew: level 2's objs made again (new entities for the next zgo 2)
/world
	view = 7
	maxx = 72
	maxy = 72
	maxz = 2
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/obj/thing
	icon = 'tiles.dmi'
	icon_state = "crate"
	mouse_opacity = 0

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/player/Login()
	..()
	loc = locate(34, 36, 1)
	client.fps = 60

var/pacing = 0

/world/New()
	..()
	for(var/turf/T in block(locate(1, 1, 1), locate(world.maxx, world.maxy, 1)))
		new /obj/thing(T)
	for(var/turf/T in block(locate(1, 1, 2), locate(world.maxx, world.maxy, 2)))
		new /obj/thing(T)
		new /obj/thing(T)
		new /obj/thing(T)

/mob/player/verb/pace(n as num)
	pacing++
	var/me = pacing
	spawn(0)
		var/dir = EAST
		while(pacing == me)
			for(var/i in 1 to n)
				if(pacing != me)
					break
				step(src, dir)
				sleep(1)
			dir = dir == EAST ? WEST : EAST

/mob/player/verb/halt()
	pacing++

/mob/player/verb/zgo(z as num)
	pacing++
	loc = locate(34, 36, z)

// renew: level 2's objs deleted and made again (new entities for the next enter)
/mob/player/verb/renew()
	for(var/turf/T in block(locate(1, 1, 2), locate(world.maxx, world.maxy, 2)))
		for(var/obj/thing/O in T)
			del(O)
		new /obj/thing(T)
		new /obj/thing(T)
		new /obj/thing(T)
