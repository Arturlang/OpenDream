// Atoms made, animated and deleted in one tick: the animation events go out, the atoms never reach the client.
// The client holds such events until the atom comes; it kept them for ever.
/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1
	fps = 20

/turf
	icon = 'arrow.dmi'
	icon_state = "floor"

/mob
	icon = 'arrow.dmi'
	icon_state = "dot"

/obj/arrow
	name = "arrow"
	icon = 'arrow.dmi'
	icon_state = "arrow"

/mob/Login()
	..()
	loc = locate(3, 2, 1)
	new /obj/arrow(locate(3, 3, 1))
	spawn(10)
		for(var/i in 1 to 5)
			var/obj/arrow/A = new(locate(2, 3, 1))
			animate(A, alpha = 0, time = 10)
			animate(pixel_x = 8, time = 10)
			del(A)
			sleep(2)
