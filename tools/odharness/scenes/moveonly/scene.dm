// /tg/ bolas (icons/obj/weapons/restraints.dmi "bola", "bola_r", "gonbola"): the state exists only as a movement
// state (movement = 1, 4 frames). m.dmi: "spin" movement only (red, green, blue, yellow, 3 ticks each); "both" a
// normal state (magenta) and a movement state (cyan, white).
// 4,6: "spin" at rest. 6,6: "both" at rest. A mover with "spin" steps 3 tiles along row 4, then rests 2 s.

/world
	view = 3
	maxx = 12
	maxy = 12
	maxz = 1
	fps = 20
	turf = /turf/floor

/client
	fps = 60

/turf/floor
	icon = 'm.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/obj/spin
	icon = 'm.dmi'
	icon_state = "spin"

/obj/both
	icon = 'm.dmi'
	icon_state = "both"

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	new /obj/spin(locate(4, 6, 1))
	new /obj/both(locate(6, 6, 1))
	var/obj/spin/M = new(locate(3, 4, 1))
	spawn(5)
		mover_loop(M)

/proc/mover_loop(obj/M)
	var/d = EAST
	while(M)
		for(var/i in 1 to 3)
			M.glide_size = 8
			step(M, d)
			sleep(2)
		d = (d == EAST) ? WEST : EAST
		sleep(20)
