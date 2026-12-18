// UI-37: a press and release on the same object with a small move between them (playtest: "drag clicking on a button
// does not register a click"). HUD: a 96x32 button at screen_loc 1,5 (top row, cells 1-3) and a 32x32 one at 5,5.
// Map: a box at 3,3. Each logs Click() and MouseDrop() to world.log ("UI37 CLICK name", "UI37 DROP name on over").
/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/atom/movable/hud
	icon = 'wide.dmi'
	icon_state = "wide"
	name = "wide"
	screen_loc = "1,5"

/atom/movable/hud/other
	icon = 'tiles.dmi'
	icon_state = "other"
	name = "other"
	screen_loc = "5,5"

/obj/box
	icon = 'tiles.dmi'
	icon_state = "box"
	name = "box"

/atom/Click()
	world.log << "UI37 CLICK [name]"

/atom/MouseDrop(over)
	world.log << "UI37 DROP [name] on [over]"

/mob
	icon = null

/mob/Login()
	..()
	loc = locate(3, 3, 1)
	client.screen += new /atom/movable/hud
	client.screen += new /atom/movable/hud/other
	new /obj/box(locate(3, 3, 1))
	world.log << "UI37 ready"
