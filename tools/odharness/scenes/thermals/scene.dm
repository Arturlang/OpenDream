// TG-7 (/tg/ thermals show objs and mobs through walls). The viewer at 4,4, an opaque wall on x = 5, behind it a
// red obj at 6,5 and a blue mob at 6,3. mob.sight from -D: SM = SEE_MOBS (tg thermals), SO = SEE_OBJS,
// ST = SEE_TURFS. BYOND draws behind the wall only what the flags let it: SEE_MOBS the mob, not the obj.
// OD drew all movables when the sight had SEE_MOBS or SEE_OBJS.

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

/obj/thing
	icon = 'tiles.dmi'
	icon_state = "obj"

/mob/thing
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/me
	icon = 'tiles.dmi'
	icon_state = "me"

/world/New()
	..()
	for(var/y in 1 to 7)
		new /turf/wall(locate(5, y, 1))
	new /obj/thing(locate(6, 5, 1))
	new /mob/thing(locate(6, 3, 1))

/mob/me/Login()
	..()
	loc = locate(4, 4, 1)
	var/s = 0
#ifdef SM
	s |= SEE_MOBS
#endif
#ifdef SO
	s |= SEE_OBJS
#endif
#ifdef ST
	s |= SEE_TURFS
#endif
	sight = s
