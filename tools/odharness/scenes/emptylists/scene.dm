// PERF-47: atoms that make no sprites must keep their (empty) sprite lists. /tg/ has a lighting object on each turf;
// with engine lighting on their icon file is hidden (od_light_hide), so each made no sprite, was never kept and was
// made again each frame: ~1200 misses a frame for a ghost with a 34x30 view. Here: a "light" obj (lights.dmi, hidden
// when engine lighting is on) on each of the 40x30 turfs, and a few visible crates. The eye stands at 20,15.
/world
	view = "34x30"
	maxx = 40
	maxy = 30
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	icon = null
	var/pacing = 0

// keptlooks: the eye walks (with its glide) between x 17 and 23 while on: the view moves over a still scene
/mob/eye/verb/pace()
	pacing = !pacing
	if(!pacing)
		return
	spawn()
		var/d = EAST
		while(pacing)
			if(x >= 23)
				d = WEST
			else if(x <= 17)
				d = EAST
			step(src, d)
			sleep(3)

/mob/eye/Login()
	..()
	loc = locate(20, 15, 1)
	client.fps = 60

/obj/light
	icon = 'lights.dmi'
	icon_state = "crate"
	layer = 5

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "crate"

/world/New()
	..()
	// The engine light on (full ambient: the picture stays bright); its light objects hidden for who turned it on
	od_light_plane(10, 1)
	od_light_hide('lights.dmi')
	for(var/turf/T in world)
		new /obj/light(T)
	for(var/x in list(5, 15, 25, 35))
		new /obj/crate(locate(x, 10, 1))
	new /obj/crate/pulse(locate(20, 20, 1))
	new /obj/crate/still_anim(locate(10, 20, 1))

// An animate() reaches only the clients that are there: started at each login
/obj/crate/pulse
/obj/crate/still_anim

// keptlooks: changes a kept look must see at once (a move; a new look: a state the file lacks draws nothing)
/mob/eye/verb/moveacrate()
	for(var/obj/crate/C in locate(5, 10, 1))
		C.loc = locate(6, 11, 1)
		return

/mob/eye/verb/relight()
	for(var/obj/light/L in locate(8, 8, 1))
		L.icon_state = "lit"

/mob/eye/Login()
	..()
	// Each frame is drawn (not held): a crate whose alpha moves by one level
	for(var/obj/crate/pulse/C in world)
		animate(C, alpha = 254, time = 5, loop = -1)
		animate(alpha = 255, time = 5)
	// A running animation that changes nothing seen: its icon's look is worked out each frame (parallelcollect: left
	// to the main thread)
	for(var/obj/crate/still_anim/D in world)
		animate(D, transform = matrix(), time = 10, loop = -1)
		animate(transform = matrix(), time = 10)
