// T67: a tile with 500 items (TGMC: a cargo order of rouny plushies), and a mob that walks over it.
// Verb walk N: the mob walks N tiles east and back through the stack, one step each 2 ticks.
// Verb stack N: N more items on the stack tile.
/world
	view = 5
	maxx = 11
	maxy = 11
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/obj/item/plush
	name = "plush"
	icon = 'debris.dmi'
	icon_state = "rock"

/obj/item/plush/New()
	..()
	pixel_x = rand(-6, 6)
	pixel_y = rand(-6, 6)

/mob/Login()
	..()
	loc = locate(4, 6, 1)

/mob/verb/stack(n as num)
	for(var/i in 1 to n)
		new /obj/item/plush(locate(6, 6, 1))

/mob/verb/walk(n as num)
	set waitfor = FALSE
	for(var/i in 1 to n)
		step(usr, EAST)
		sleep(1)
	for(var/i in 1 to n)
		step(usr, WEST)
		sleep(1)

/world/New()
	..()
	for(var/i in 1 to 500)
		new /obj/item/plush(locate(6, 6, 1))

/client
	fps = 60

// Verb row Y: the mob goes to (4, Y): row 6 has the stack, others not
/mob/verb/row(y as num)
	loc = locate(4, y, 1)

// TGMC's plushies squeak when something enters their tile (datum/component/squeak, connect_loc: playsound of
// 'sound/items/dollsqueak.ogg' to each listener): 500 plushies, 500 sounds in one tick
/turf/floor/Entered(atom/movable/A)
	..()
	if(!ismob(A))
		return
	for(var/obj/item/plush/P in src)
		for(var/mob/M in hearers(7, src))
			if(M.client)
				M << sound('squeak.wav', volume = 50)
