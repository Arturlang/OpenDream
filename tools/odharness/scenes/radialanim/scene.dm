// TGMC radial menu (T20: choices blank until the mouse goes over one). show_radial_menu makes new slices, then in one
// tick: transform scale 0.1, animate(pixel_x, pixel_y, transform), alpha 255, then the choice icon as an overlay
// (a mutable_appearance with RESET_TRANSFORM). The slices go in the vis_contents of an image in client.images.
// Here the slice is white and its choice overlay is blue: a drawn choice is blue. A new menu each 2 s.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "floor"

/obj/slice
	icon = 'tiles.dmi'
	icon_state = "white"
	layer = 10

/proc/set_slice(obj/slice/E, px, py, order)
	var/matrix/starting = matrix()
	starting.Scale(0.1, 0.1)
	E.transform = starting
	animate(E, pixel_x = px, pixel_y = py, transform = matrix(), time = order * 0.5)
	E.alpha = 255
	E.overlays.Cut()
	var/mutable_appearance/MA = new /mutable_appearance(image('tiles.dmi', icon_state = "white"))
	MA.color = "#0000ff"
	MA.layer = 11
	MA.appearance_flags |= RESET_TRANSFORM
	E.overlays += MA

// TGMC projectile (T42: no sprite at first): made invisible, turned, animated, then invisibility 0 in the same tick
/obj/bullet
	name = "bullet"
	icon = 'tiles.dmi'
	icon_state = "white"
	color = "#ff0000"
	invisibility = 101

/proc/fire()
	var/obj/bullet/B = new(locate(2, 2, 1))
	B.transform = turn(matrix(), 45)
	animate(B, pixel_x = 96, time = 15)
	B.invisibility = 0
	spawn(18)
		del(B)

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	spawn(5)
		var/image/holder
		while(client)
			if(holder)
				client.images -= holder
			holder = image(icon = 'tiles.dmi', loc = src, icon_state = "nothing", layer = 9)
			var/list/slices = list()
			for(var/i in 1 to 3)
				var/obj/slice/E = new
				E.name = "slice[i]"
				set_slice(E, (i - 2) * 64, 64, i)
				slices += E
			holder.vis_contents += slices
			client.images += holder
			fire()
			sleep(20)
