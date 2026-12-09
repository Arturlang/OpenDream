// TG-36 (/tg/ chameleon projector: full bright view). The mob goes into an obj (green box at 4,4) that is
// client.eye, EYE_PERSPECTIVE, as tg's chameleon dummy. sight and see_invisible are the mob's: see_invisible 25,
// sight SEE_MOBS. 2,4: obj invisibility 20 (tg's lighting objects) -> yellow seen. 2,2: invisibility 30 -> not seen
// (floor). 6,3: a blue mob behind the wall on x = 5 -> seen (SEE_MOBS).
// OD took sight and see_invisible from the eye: an obj has none, so 0 and 0: tg's lighting was not drawn.

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/me

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/wall
	icon = 'tiles.dmi'
	icon_state = "wall"
	opacity = 1

/obj/box
	icon = 'tiles.dmi'
	icon_state = "box"

/obj/lit
	icon = 'tiles.dmi'
	icon_state = "lit"
	invisibility = 20

/obj/hid
	icon = 'tiles.dmi'
	icon_state = "hid"
	invisibility = 30

/mob/thing
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/me
	icon = 'tiles.dmi'
	icon_state = "mob"
	see_invisible = 25
	sight = SEE_MOBS

/world/New()
	..()
	for(var/y in 1 to 7)
		new /turf/wall(locate(5, y, 1))
	new /obj/lit(locate(2, 4, 1))
	new /obj/hid(locate(2, 2, 1))
	new /mob/thing(locate(6, 3, 1))

/mob/me/Login()
	..()
	var/obj/box/B = new(locate(4, 4, 1))
	loc = B
	client.perspective = EYE_PERSPECTIVE
	client.eye = B
	// TG-29 (/tg/ xenobio camera marker): a client image (no override) on an obj with invisibility 60, as tg's
	// camera eye marker on its eye mob
	var/obj/hid/E = new(locate(2, 6, 1))
	E.invisibility = 60
	client.images += image('tiles.dmi', E, "img", 5)
