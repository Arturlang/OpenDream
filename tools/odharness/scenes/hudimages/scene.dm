// TGMC's data HUDs. At login client.images gets an image for every mob in the world, most of them far away, and the images
// change later. The player then moves to them, or looks through the eyes of one on another level.
/world
	view = 4
	maxx = 100
	maxy = 100
	maxz = 2
	fps = 20
	turf = /turf/floor
	mob = /mob/viewer

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'ghost.dmi'
	icon_state = "ghost"

// Only visible through its image, like TGMC's order marker
/obj/marker
	icon = 'ghost.dmi'
	icon_state = "none"

/mob/other
	var/image/hud

/mob/other/New(where, called)
	..()
	name = called
	hud = image('ghost.dmi', src, "")
	hud.name = "hud_[called]"
	hud.pixel_x = 8

var/list/others = list()

/world/New()
	..()
	for(var/called in list("plain", "gone", "again", "from", "to"))
		others[called] = new /mob/other(locate(78 + others.len, 80, 1), called)
	others["watched"] = new /mob/other(locate(50, 50, 2), "watched")

/mob/viewer/Login()
	..()
	name = "viewer"
	loc = locate(10, 10, 1)
	for(var/called in others)
		var/mob/other/M = others[called]
		if(called != "to")
			client.images |= M.hud
	spawn(5)
		var/mob/other/gone = others["gone"]
		client.images -= gone.hud
		var/mob/other/again = others["again"]
		client.images -= again.hud
		client.images |= again.hud
		var/mob/other/from = others["from"]
		from.hud.loc = others["to"]
		for(var/called in others)
			var/mob/other/M = others[called]
			M.hud.icon_state = "ghost"

/mob/verb/gofar()
	loc = locate(80, 82, 1)

/mob/verb/gonear()
	loc = locate(10, 10, 1)

/mob/verb/order()
	var/obj/marker/O = new(locate(x + 1, y + 1, z))
	var/image/I = image('ghost.dmi', O, "")
	client.images |= I
	I.name = "hud_order"
	I.icon_state = "ghost"

/mob/verb/watch()
	var/mob/other/watched = others["watched"]
	var/refs = refcount(watched)
	client.perspective = EYE_PERSPECTIVE
	client.eye = watched
	watched.hud.name = "hud_watched refs+[refcount(watched) - refs]"

// Moves the key to another body, like joining from the lobby. TGMC clears client.images at each login
/mob/body/Login()
	..()
	name = "body"

/mob/body/clears/Login()
	..()
	client.images = list()

/mob/verb/newbody()
	var/mob/body/B = new(locate(10, 10, 1))
	B.key = key

/mob/verb/newbody_clears()
	var/mob/body/clears/B = new(locate(80, 82, 1))
	B.key = key

// Only visible through its image
/mob/verb/bare()
	var/obj/O = new(locate(x - 1, y + 1, z))
	var/image/I = image('ghost.dmi', O, "")
	client.images |= I
	I.name = "hud_bare"
	I.overlays += "ghost"

/mob/verb/stopwatch()
	client.eye = client.mob
	client.perspective = MOB_PERSPECTIVE
