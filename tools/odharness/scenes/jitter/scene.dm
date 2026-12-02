// TGMC's do_jitter_animation with set moves: a parallel animate() out, then a chained one back, 6 loops. Each arrow
// is named after its move ("x3y0": 3 px right) and starts again every 3 s. Client case "jitter": each arrow that
// has a move must move in each cycle. OD cut an animated offset to a whole pixel toward zero: a 1 px move never showed.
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

/mob
	icon = 'arrow.dmi'
	icon_state = "dot"

/obj/arrow
	icon = 'arrow.dmi'
	icon_state = "arrow"
	var/dx = 0
	var/dy = 0

/obj/arrow/proc/jitter(jitter_duration = 2, jitter_loops = 6)
	var/final_pixel_x = initial(pixel_x)
	var/final_pixel_y = initial(pixel_y)
	animate(src, pixel_x = pixel_x + dx, pixel_y = pixel_y + dy, time = jitter_duration, loop = jitter_loops, flags = ANIMATION_PARALLEL)
	animate(pixel_x = final_pixel_x, pixel_y = final_pixel_y, time = jitter_duration, loop = jitter_loops)

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/list/arrows = list()
	var/x = 1
	for(var/list/move in list(list(3, 0), list(3, 1), list(0, 1), list(-3, -1), list(4, 0), list(1, 1), list(-4, 1)))
		var/obj/arrow/A = new(locate(x, 7, 1))
		A.dx = move[1]
		A.dy = move[2]
		A.name = "x[A.dx]y[A.dy]"
		arrows += A
		x++
	spawn(0)
		while(TRUE)
			for(var/obj/arrow/A in arrows)
				A.transform = null
				A.alpha = 255
				A.color = null
				A.pixel_x = 0
				A.pixel_y = 0
				A.jitter()
			sleep(30)
