// When an animate() starts on the client. Each 1.5 s the dot jumps back to the bottom (pixel_y = 0) and animate()
// takes it up 32 px in 1 s, in one tick. BYOND (scenes/easing film, regress/golden/client_easing.json) shows the
// jump at once and the move after it: the move lags the jump by about 30 ms. OD started the clock at the tick the
// event came in, which is one tick before the frame that first draws it, so it finished one tick (50 ms) early.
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
			animate(D, pixel_y = 32, time = 10)
			sleep(15)
