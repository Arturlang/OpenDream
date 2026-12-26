// animate(O, appearance = look). Every 2.5 s an obj that looks like the floor animates to a magenta state with a blue
// colour and pixel_x 64, over 2 s. The state changes at the start while the colour and position blend.

/world
	view = 3
	maxx = 12
	maxy = 12
	maxz = 1
	fps = 20
	turf = /turf/floor

/client
	fps = 60

/turf/floor
	icon = 'm.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/obj/blend
	icon = 'm.dmi'
	icon_state = "floor"

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/obj/blend/O = new(locate(4, 6, 1))
	spawn(5)
		blend_loop(O)

/proc/blend_loop(obj/O)
	var/mutable_appearance/look = new(O)
	look.icon_state = "both"
	look.color = "#0000ff"
	look.pixel_x = 64
	var/start = O.appearance
	while(O)
		O.appearance = start
		animate(O, appearance = look, time = 20)
		sleep(25)
