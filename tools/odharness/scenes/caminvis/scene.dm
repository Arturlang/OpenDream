// /tg/'s camera console, where a screen object shows the camera's turfs through its vis_contents. The same 7x7 turfs are
// on the main map and on "cam". BYOND draws both maps the same, except that "cam" shows turfs of any invisibility.
// Rows from the bottom:
// 1: red objs with invisibility 0, 20, 25, 26, 60, 100, 101
// 2: turfs with invisibility 26 and 101, a turf with 101 under a blue obj, an obj in an obj's contents, a shown obj
//    with items of invisibility 0 and 101 in its vis_contents
// 3: hidden objs with a client image: a plain one, an override one, one in the vis_contents of a shown obj
// 6: screen objects with invisibility 0, 25, 60 and 101, on both maps
// The mob's see_invisible is 25. The verb "ghostsee" (-D GHOST for BYOND) sets it to 101.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'icons.dmi'
	icon_state = "floor"

/turf/hidden
	icon = 'icons.dmi'
	icon_state = "turf"
	invisibility = 101

/turf/hidden/less
	invisibility = 26

/obj
	icon = 'icons.dmi'
	icon_state = "red"

/mob/player
	icon = 'icons.dmi'
	icon_state = "me"
	see_invisible = 25

/world/New()
	..()
	var/list/levels = list(0, 20, 25, 26, 60, 100, 101)
	for(var/i in 1 to 7)
		var/obj/O = new(locate(i, 1, 1))
		O.invisibility = levels[i]
	new /turf/hidden/less(locate(1, 2, 1))
	new /turf/hidden(locate(2, 2, 1))
	new /turf/hidden(locate(3, 2, 1))
	var/obj/on_hidden = new(locate(3, 2, 1))
	on_hidden.icon_state = "blue"
	var/obj/holder = new(locate(4, 2, 1))
	holder.icon_state = "green"
	new /obj(holder)
	for(var/i in 5 to 6)
		var/obj/shows = new(locate(i, 2, 1))
		shows.icon_state = "green"
		var/obj/item = new
		item.icon_state = "yellow"
		item.invisibility = i == 5 ? 0 : 101
		shows.vis_contents += item

/client/New()
	. = ..()
	var/obj/bg = new
	bg.icon_state = "bg"
	bg.screen_loc = "cam:1,1 to 7,7"
	bg.layer = 1
	screen += bg
	var/obj/view = new
	view.icon = null
	view.screen_loc = "cam:1,1"
	view.layer = 2
	for(var/turf/T in block(locate(1, 1, 1), locate(7, 7, 1)))
		view.vis_contents += T
	screen += view

	var/list/levels = list(0, 25, 60, 101)
	for(var/i in 1 to 4)
		for(var/map in list("", "cam:"))
			var/obj/S = new
			S.icon_state = "blue"
			S.invisibility = levels[i]
			S.screen_loc = "[map][i],6"
			S.layer = 10
			screen += S

	for(var/i in 1 to 2)
		var/obj/O = new(locate(i, 3, 1))
		O.invisibility = 101
		var/image/I = image('icons.dmi', O, "yellow")
		I.override = i == 2
		images += I
	var/obj/holder = new(locate(3, 3, 1))
	holder.icon_state = "green"
	var/obj/item = new
	item.invisibility = 101
	holder.vis_contents += item
	images += image('icons.dmi', item, "yellow")

/mob/player/Login()
	..()
	loc = locate(4, 4, 1)
#ifdef GHOST
	see_invisible = 101
#endif
	world.log << "ready"
	text2file("ready", "events_byond.txt")

/mob/verb/ghostsee()
	see_invisible = 101
