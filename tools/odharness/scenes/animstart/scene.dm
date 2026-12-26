// When an animate() starts on the client. Each 1.5 s the dot jumps back to the bottom (pixel_y = 0) and animate()
// takes it up 32 px in 1 s, in one tick. OD started the clock at the tick the event came in, a tick before the frame
// that first draws it: the move was 50 ms on when the jump showed, and ended 50 ms early. BYOND's easing film
// (regress/golden/client_easing.json) fits a start about half a tick (25 ms) before that frame.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/obj/dot
	icon = 'arrow.dmi'
	icon_state = "dot"

var/global/animstart_started = FALSE

/mob/Login()
	..()
	loc = locate(5, 9, 1)
	if(animstart_started)
		return
	animstart_started = TRUE
	var/obj/dot/D = new(locate(5, 4, 1))
	spawn(10)
		while(TRUE)
			D.pixel_y = 0
#ifdef FAST // For filming, 3 ms per pixel
			animate(D, pixel_y = 160, time = 5)
			sleep(8)
#else
			animate(D, pixel_y = 32, time = 10)
			sleep(15)
#endif

// The case counts frames: draw at 60, not at world.fps (client.fps 0 means world.fps, as on BYOND)
/client
#ifdef FPS
	fps = FPS
#else
	fps = 60
#endif
