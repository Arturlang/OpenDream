/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/floor/New()
	..()
	color = (x + y) % 2 ? "#303840" : "#404850"

/mob
	invisibility = 101

/obj/foam
	icon = 'foam.dmi'
	icon_state = "greyscalefoam"
	layer = 3.9
	mouse_opacity = 0
	animate_movement = NO_STEPS
	var/spread_amount = 3
	var/lifetime = 15

/obj/foam/New()
	..()
	world.log << "FOAM [world.time] new [x],[y]"
	spawn(0)
		while(src)
			sleep(2)
			if(!process())
				return

/obj/foam/proc/process()
	lifetime--
	if(lifetime < 1)
		flick("[icon_state]-disolve", src)
		world.log << "FOAM [world.time] flick [x],[y]"
		spawn(5)
			world.log << "FOAM [world.time] del [x],[y]"
			del(src)
		return FALSE
	if(--spread_amount < 0)
		return TRUE
	for(var/d in list(NORTH, SOUTH, EAST, WEST))
		var/turf/T = get_step(src, d)
		if(!T || (locate(/obj/foam) in T))
			continue
		var/obj/foam/F = new type(T)
		F.spread_amount = spread_amount
		F.color = color
	return TRUE

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	spawn(20)
		while(client)
			var/obj/foam/F = new(locate(5, 5, 1))
			F.color = "#a0f0b0"
			sleep(60)
