// The map is in pane "map_screen", shown by child "selector" of pane "mapwindow", shown by child "split" of
// "mainwindow". Only mapwindow has on-status: it puts the text in its label "status_bar", as /tg/'s skin does.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	name = "floor"
	icon = 'arrow.dmi'
	icon_state = "floor"

/obj/crate
	name = "crate"
	icon = 'arrow.dmi'
	icon_state = "arrow"

/mob
	name = "tester"
	icon = 'arrow.dmi'
	icon_state = "dot"

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	new /obj/crate(locate(5, 4, 1))
