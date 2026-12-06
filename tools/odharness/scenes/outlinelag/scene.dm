// TGMC TAD landing outline (T48): 28 images in client.images follow the navigation eye; each tick the eye
// steps a tile and each image is moved by image.loc. 5 s after login: 40 steps east, one each tick, a 3 s
// stop, 40 steps west, a 3 s stop, and again.
/world
	view = 5
	maxx = 70
	maxy = 15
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
	var/list/outline = list()

/mob/viewer/Login()
	..()
	name = "viewer"
	loc = locate(10, 8, 1)
	for(var/dx in -3 to 3)
		for(var/dy in -2 to 1)
			var/image/I = image('ghost.dmi', loc, "ghost")
			I.color = "#00ff00"
			I.layer = 10
			I.loc = locate(x + dx, y + dy, z)
			outline[I] = list(dx, dy)
			client.images += I
	spawn(50)
		var/step = 1
		while(client)
			for(var/i in 1 to 40)
				loc = locate(x + step, y, z)
				for(var/image/I in outline)
					var/list/d = outline[I]
					I.loc = locate(x + d[1], y + d[2], z)
				sleep(world.tick_lag)
			step = -step
			sleep(30)
