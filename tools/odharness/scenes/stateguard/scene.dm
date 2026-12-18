// NET-46: one entity's state throws on the client. The engine asked for a full state; the server's entity budget
// (1024 a tick) cut it, and the client deleted every entity it lacked: the view emptied and came back. A 60x60 map
// with an obj on each turf (3,600 objs, 1,681 in the 41x41 view), and a blinker east of the player that changes
// colour each tick (a sprite state each tick: the one the client's test switch makes throw).
// Map: view 20, player at 30,30: tile x,y is drawn at left (x-10)*32, top (50-y)*32 of the 1312 px map.
/world
	view = 20
	maxx = 60
	maxy = 60
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/obj/dot
	icon = 'tiles.dmi'
	icon_state = "mob"
	name = "dot"

/obj/blinker
	icon = 'tiles.dmi'
	icon_state = "mob"
	name = "blinker"

/obj/blinker/New()
	..()
	spawn
		while(src)
			color = color == "#ff0000" ? "#00ff00" : "#ff0000"
			sleep(1)

/world/New()
	..()
	for(var/turf/T in world)
		if(T.x == 31 && T.y == 30)
			new /obj/blinker(T)
		else if(T.x != 30 || T.y != 30)
			var/obj/dot/D = new(T)
			D.color = rgb((T.x * 37) % 256, (T.y * 53) % 256, ((T.x + T.y) * 17) % 256)
			D.transform = matrix() * 0.5
	world.log << "STATEGUARD ready"

/mob/Login()
	..()
	loc = locate(30, 30, 1)
