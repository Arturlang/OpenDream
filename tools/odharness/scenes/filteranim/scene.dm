// animate() of a filter. "pulse": /tg/ healthdoll, an outline from alpha 0 to 200 and back, 1 s each, forever.
// "grow": a blur 0 to 3 in 2 s, beside the arrow's own pixel_y animation (both must run). "resync": every 3 s
// animate(F) stops it, then it starts again (the healthdoll's re-sync). Client case "filteranim".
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

/proc/pulse(obj/O)
	var/F = O.filters[1]
	animate(F, alpha = 200, time = 10, loop = -1)
	animate(alpha = 0, time = 10)

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/obj/arrow/P = new(locate(3, 6, 1))
	P.name = "pulse"
	P.filters += filter(type = "outline", color = "#FF0033", alpha = 0, size = 2)
	pulse(P)

	var/obj/arrow/G = new(locate(5, 6, 1))
	G.name = "grow"
	animate(G, pixel_y = 8, time = 20, loop = -1)
	animate(pixel_y = 0, time = 20)
	G.filters += filter(type = "blur", size = 0)
	animate(G.filters[1], size = 3, time = 20, loop = -1)
	animate(size = 0, time = 20)

	var/obj/arrow/R = new(locate(7, 6, 1))
	R.name = "resync"
	R.filters += filter(type = "outline", color = "#00FF00", alpha = 0, size = 2, name = "wound_outline")
	spawn(0)
		while(TRUE)
			var/F = R.filters["wound_outline"]
			animate(F)
			animate(F, alpha = 200, time = 10, loop = -1)
			animate(alpha = 0, time = 10)
			sleep(30)
