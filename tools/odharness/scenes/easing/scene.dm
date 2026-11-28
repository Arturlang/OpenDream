// Easing curves: column x = curve + 1 (LINEAR, SINE, CIRCULAR, CUBIC, BOUNCE, ELASTIC, BACK, QUAD, JUMP), row y = 1, 3,
// 5, 7 for no flag, EASE_IN, EASE_OUT, both. Each dot goes up 48 px in 2 s, again every 2.2 s. Measure with odh.py
// film on both engines and scenes/easing/measure.py.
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
	var/easing = 0

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/list/flags = list(0, EASE_IN, EASE_OUT, EASE_IN | EASE_OUT)
	var/list/dots = list()
	for(var/curve in 0 to 8)
		for(var/row in 1 to 4)
			var/obj/dot/D = new(locate(curve + 1, row * 2 - 1, 1))
			D.easing = curve | flags[row]
			D.name = "[curve] [row - 1]"
			dots += D
	spawn(0)
		while(TRUE)
			for(var/obj/dot/D in dots)
				D.pixel_y = 0
				animate(D, pixel_y = 48, time = 20, easing = D.easing)
			sleep(22)
