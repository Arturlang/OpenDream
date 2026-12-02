// animate() loop counts. One dot a column, started together every 8 s after 1 s at rest at the bottom (animate(D) to
// stop, then pixel_y = 0). Columns 1-6 go up 96 px and down again (two steps of 0.3 s), so each pass shows:
//   1: no loop argument   2: loop = 0   3: loop = 1   4: loop = 2   5: loop = 3   6: loop = -1
//   7: one step up, loop = 3
// Film both engines (odh.py film <by|od> 17000 animloop --scene); measure.py prints each dot's height over time.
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

var/global/animloop_started = FALSE

/mob/Login()
	..()
	loc = locate(5, 9, 1)
	if(animloop_started) // a second login must not make a second set of dots
		return
	animloop_started = TRUE
	var/list/dots = list()
	for(var/column in 1 to 7)
		dots += new /obj/dot(locate(column, 2, 1))
	spawn(20)
		while(TRUE)
			// All dots at rest at the bottom for 1 s, then one start for each
			for(var/obj/dot/R in dots)
				animate(R)
				R.pixel_y = 0
			sleep(10)
			var/obj/dot/D = dots[1]
			animate(D, pixel_y = 96, time = 3)
			animate(pixel_y = 0, time = 3)
			D = dots[2]
			animate(D, pixel_y = 96, time = 3, loop = 0)
			animate(pixel_y = 0, time = 3)
			D = dots[3]
			animate(D, pixel_y = 96, time = 3, loop = 1)
			animate(pixel_y = 0, time = 3)
			D = dots[4]
			animate(D, pixel_y = 96, time = 3, loop = 2)
			animate(pixel_y = 0, time = 3)
			D = dots[5]
			animate(D, pixel_y = 96, time = 3, loop = 3)
			animate(pixel_y = 0, time = 3)
			D = dots[6]
			animate(D, pixel_y = 96, time = 3, loop = -1)
			animate(pixel_y = 0, time = 3)
			// One step: each pass starts where the last one ended, so nothing shows after the first
			D = dots[7]
			animate(D, pixel_y = 96, time = 3, loop = 3)
			sleep(70)
