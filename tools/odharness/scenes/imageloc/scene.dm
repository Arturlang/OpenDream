// TGMC shuttle docker (T26): the landing outline is images in client.images, made on one turf, then moved by
// image.loc each time the eye moves (and recoloured). BYOND draws each image at its loc of now.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/viewer

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/viewer
	icon = 'ghost.dmi'
	icon_state = "ghost"

/mob/viewer/Login()
	..()
	name = "viewer"
	loc = locate(5, 5, 1)
	var/turf/origin = locate(5, 5, 1)
	// "walker": made on the origin, moved before it is shown, then moved along the row each 0.4 s
	var/image/walker = image('ghost.dmi', origin, "ghost")
	walker.name = "walker"
	walker.color = "#ff0000"
	walker.layer = 10
	walker.loc = locate(2, 7, 1)
	// Adds a list with associated values, like the docker's list of offsets. Only the images should be added
	var/list/offsets = list()
	offsets[walker] = list(1, 2)
	client.images += offsets
	// "late": shown first, moved after
	var/image/late = image('ghost.dmi', origin, "ghost")
	late.name = "late"
	late.color = "#0000ff"
	late.layer = 10
	client.images += late
	late.loc = locate(8, 3, 1)
	// "gone": moved, then taken out of client.images: it must not stay on the old or new turf
	var/image/gone = image('ghost.dmi', locate(2, 2, 1), "ghost")
	gone.name = "gone"
	gone.color = "#00ff00"
	gone.layer = 10
	client.images += gone
	spawn(10)
		gone.loc = locate(3, 2, 1)
		sleep(2)
		client.images -= gone
	spawn(5)
		var/x = 2
		while(client)
			x = x >= 8 ? 2 : x + 1
			walker.loc = locate(x, 7, 1)
			sleep(4)
