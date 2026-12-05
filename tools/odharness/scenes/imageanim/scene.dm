// TGMC interact designator (T2): a copy of the ordering mob is an image with override, animated (a colour flash)
// before it goes into client.images. BYOND runs the animation from the animate() call; the client sees the flash.
// "flash": animated, then shown. "shown": shown, then animated (control). Both again each 2 s.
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
	var/mob/other = new /mob(locate(3, 5, 1))
	other.icon = 'ghost.dmi'
	other.icon_state = "ghost"
	spawn(10)
		while(client)
			var/image/flash = image(loc = src)
			flash.appearance = appearance
			flash.name = "flash"
			flash.override = TRUE
			animate(flash, color = "#00ff00", time = 3, loop = 2)
			animate(color = null, time = 3)
			client.images += flash
			var/image/shown = image(loc = other)
			shown.appearance = other.appearance
			shown.name = "shown"
			shown.override = TRUE
			client.images += shown
			animate(shown, color = "#00ff00", time = 3, loop = 2)
			animate(color = null, time = 3)
			var/turf/T = locate(5, 7, 1)
			var/image/floor = image(loc = T)
			floor.appearance = T.appearance
			floor.name = "floorcopy"
			floor.override = TRUE
			animate(floor, color = "#00ff00", time = 3, loop = 2)
			animate(color = null, time = 3)
			client.images += floor
			sleep(10)
			client.images -= flash
			client.images -= shown
			client.images -= floor
			sleep(10)
