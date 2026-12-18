// PERF-47: a looping icon state shows the same frame on each atom (the one clock). Here 1200 water turfs (2 frames)
// and 40 lamps (3 frames) loop; both states have frames of one colour, so the picture does not change while they run.
// One lamp gets its icon_state again at run time: its own clock, not shared.
/world
	view = "34x30"
	maxx = 40
	maxy = 30
	maxz = 1
	fps = 20
	turf = /turf/water
	mob = /mob/eye

/turf/water
	icon = 'loop.dmi'
	icon_state = "water"

/mob/eye
	icon = null

/mob/eye/Login()
	..()
	loc = locate(20, 15, 1)
	client.fps = 60
	// A new icon_state starts its own clock
	for(var/obj/lamp/restart/L in world)
		L.icon_state = "plain"
		L.icon_state = "lamp"

/obj/lamp
	icon = 'loop.dmi'
	icon_state = "lamp"

/obj/lamp/restart

/world/New()
	..()
	for(var/x in 1 to 40)
		new /obj/lamp(locate(x, 5, 1))
	new /obj/lamp/restart(locate(20, 20, 1))
