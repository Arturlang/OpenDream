// OD sent a tick's new appearances one tick after the states that used them, so for a tick the client drew the
// old look (TGMC: plane masters and relays swapped on a z change or body swap flashed). Each tick here the block
// gets a colour no atom had before, so every change needs a new appearance.
/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1
	fps = 20
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/obj/block
	icon = 'tiles.dmi'
	icon_state = "white"

/mob/Login()
	..()
	loc = locate(3, 3, 1)
	var/obj/block/B = new(locate(2, 3, 1))
	spawn(0)
		var/n = 0
		while(B)
			n++
			B.color = rgb(n % 256, round(n / 256) % 256, 77)
			sleep(world.tick_lag)
