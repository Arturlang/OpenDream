// TGMC static lighting keeps the light of a turf in an underlay, so each light change gives the turf an appearance
// the client has not seen. OD drew nothing for the turf until that appearance arrived: a black tile for a moment
// (seen when shooting: the bullet's light moves). Turf 3,3 here gets a new underlay colour every tick.

/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"


/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/world/New()
	..()
	var/turf/T = locate(3, 3, 1)
	// The plain floor; only its underlay changes
	spawn(10)
		var/n = 0
		while(TRUE)
			n++
			var/image/light = image('tiles.dmi', icon_state = "white")
			// A colour not used before, so every tick is an appearance the client does not have yet
			light.color = rgb(n % 256, (n / 256) % 256, 128)
			T.underlays = list(light)
			sleep(world.tick_lag)

/mob/Login()
	..()
	loc = locate(2, 2, 1)
