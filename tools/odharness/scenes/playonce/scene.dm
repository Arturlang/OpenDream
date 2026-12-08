// MISC-10: how long each frame of a play-once icon animation shows. playonce.dmi: "once1" black, red, green, blue,
// yellow, white, 1 tick (0.1 s) each, loop 1; "once2" the same at 2 ticks; "loop1" as once1, looped. Each 1.5 s
// "a" (left) gets icon_state once1 and "b" (right) once2; 1.2 s later both go back to "floor". "c" (middle) loops.
// "d" (top middle) gets flick("once2") at the same time.
// -D FPS20: world.fps 20 (TGMC and /tg/).

/world
	view = 1
	maxx = 3
	maxy = 3
	maxz = 1
#ifdef FPS20
	fps = 20
#endif
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'playonce.dmi'
	icon_state = "floor"

/obj/t
	icon = 'playonce.dmi'
	icon_state = "floor"

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(2, 2, 1)
	client.fps = 60
	var/obj/t/A = new(locate(1, 2, 1))
	A.name = "a"
	var/obj/t/B = new(locate(3, 2, 1))
	B.name = "b"
	var/obj/t/C = new(locate(2, 2, 1))
	C.name = "c"
	C.icon_state = "loop1"
	var/obj/t/D = new(locate(2, 3, 1))
	D.name = "d"
	spawn(5)
		while(TRUE)
			A.icon_state = "once1"
			B.icon_state = "once2"
			flick("once2", D)
			world.log << "playonce start [world.time]"
			sleep(12)
			A.icon_state = "floor"
			B.icon_state = "floor"
			sleep(3)
