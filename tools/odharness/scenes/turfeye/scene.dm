// BYOND lets client.eye be a turf; TGMC's reset_perspective() passes one (rappel, cameras). OD threw "Cannot set
// eye to non-movable" and the view stayed on the mob. Here the eye is a turf and the mob walks east and back:
// it must move on the screen.
/world
	view = 4
	maxx = 15
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "white"

/mob/Login()
	..()
	loc = locate(7, 5, 1)
	client.perspective = EYE_PERSPECTIVE
	client.eye = locate(7, 5, 1)
	spawn(0)
		var/d = EAST
		while(client)
			step(src, d)
			if(x >= 9)
				d = WEST
			else if(x <= 5)
				d = EAST
			sleep(4)
