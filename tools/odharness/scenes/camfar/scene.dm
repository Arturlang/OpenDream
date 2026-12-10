// TG-5 (/tg/ camera console shows the turfs only). tg's console (code/game/machinery/computer/camera.dm) puts the
// turfs a camera sees in the vis_contents of a screen object on the console's map ("<map>:1,1"), with a
// background at "<map>:1,1 to X,Y" (fill_rect). BYOND draws each turf with what is on it. OD sent the client only
// the turfs' map: objs and mobs far from the player (outside PVS) were not sent, so the console showed bare floor.
// Here the player is at 3,3; the "camera" shows 5x5 turfs around 70,10 (67 tiles away) with a red crate on 69,10
// and a blue monkey on 71,10 on the map control "cam". -D NEAR: the camera shows the turfs around the player.
/world
	view = 3
	maxx = 80
	maxy = 20
	maxz = 1
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'icons.dmi'
	icon_state = "floor"

/obj/crate
	icon = 'icons.dmi'
	icon_state = "crate"

/mob/monkey
	icon = 'icons.dmi'
	icon_state = "monkey"

/mob/player
	icon = 'icons.dmi'
	icon_state = "me"

/obj/screen
	icon = 'icons.dmi'

var/global/list/extra_holders = list()

/world/New()
	..()
	// More turf holders than screen objects, as on /tg/ (the server walks the screen then, not the holders)
	for(var/i in 1 to 4)
		var/obj/holder = new
		holder.vis_contents += locate(10 + i, 15, 1)
		extra_holders += holder
#ifdef NEAR
	new /obj/crate(locate(2, 3, 1))
	new /mob/monkey(locate(4, 3, 1))
#else
	new /obj/crate(locate(69, 10, 1))
	new /mob/monkey(locate(71, 10, 1))
#endif

/client/New()
	. = ..()
	var/obj/screen/bg = new
	bg.icon_state = "bg"
	bg.screen_loc = "cam:1,1 to 5,5"
	bg.layer = 1
	screen += bg
	var/obj/screen/view = new
	view.icon = null
	view.screen_loc = "cam:1,1"
	view.layer = 2
#ifdef NEAR
	var/cx = 3
	var/cy = 3
#else
	var/cx = 70
	var/cy = 10
#endif
	for(var/turf/T in block(locate(cx - 2, cy - 2, 1), locate(cx + 2, cy + 2, 1)))
		view.vis_contents += T
	screen += view

/mob/Login()
	..()
	loc = locate(3, 3, 1)
