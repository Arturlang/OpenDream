// TG-26: OpenDream made every movable in any vis_contents a global PVS override: each client got all of them each
// tick, also when it saw none of their holders (/tg/: ~1,100 such movables, 6-7 % of the server's main thread).
// Here the player is at 3,3; a holder obj at 70,10 (67 tiles away) has 40 objs (not on the map) in its
// vis_contents. The client must get those 40 only when it sees the holder: verb "gonear" puts the player beside it.
/world
	view = 5
	maxx = 80
	maxy = 20
	maxz = 1
	turf = /turf/floor
	mob = /mob/player
	fps = 20

/turf/floor
	icon = 'icons.dmi'
	icon_state = "floor"

/obj/crate
	icon = 'icons.dmi'
	icon_state = "crate"

/obj/holder
	icon = 'icons.dmi'
	icon_state = "monkey"

/mob/player
	icon = 'icons.dmi'
	icon_state = "me"

/world/New()
	..()
	var/obj/holder/H = new(locate(70, 10, 1))
	for(var/i in 1 to 40)
		var/obj/crate/C = new
		C.pixel_x = (i % 5) * 4
		C.pixel_y = round(i / 5) * 2
		H.vis_contents += C

/mob/Login()
	..()
	loc = locate(3, 3, 1)

/mob/verb/gonear()
	loc = locate(69, 10, 1)
