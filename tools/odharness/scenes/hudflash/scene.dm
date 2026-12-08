// RATWOOD-5 (Ratwood: "the screen border icon flashing on each mob move"). Ratwood's HUD frame
// (/atom/movable/screen/backhudl) is a 640x480 icon at "WEST-5:0,SOUTH:0" on plane 24, with a 15x15 view: the map
// grows 5 tiles to the left for it. Each step sets client vars that make OD send the client info again (Ratwood
// sets them several times a step; here client.mouse_pointer_icon, the same each time). The client reset the map
// to the bare view on each such message: one frame without the frame. The frame is magenta at alpha 128.
// -D NOCURSOR: no mouse_pointer_icon set (bisect). -D NOSTOP: no stop_looking() lines.

/world
	view = "15x15"
	maxx = 40
	maxy = 20
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/walker

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/atom/movable/screen/backhudl
	icon = 'hud.dmi'
	icon_state = ""
	name = "backhudl"
	screen_loc = "WEST-5:0,SOUTH:0"
	layer = 23.6
	plane = 24
	mouse_opacity = 0

// Ratwood draws the map through plane masters
/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"

/atom/movable/screen/plane_master/game
	plane = 0

/atom/movable/screen/plane_master/hud
	plane = 24

/mob/walker
	name = "walker"
	icon = 'tiles.dmi'
	icon_state = "mob"
	glide_size = 8

/mob/walker/Login()
	..()
	client.fps = 60
	client.screen += new /atom/movable/screen/backhudl
	client.screen += new /atom/movable/screen/plane_master/game
	client.screen += new /atom/movable/screen/plane_master/hud
	loc = locate(15, 10, 1)
	spawn(0)
		var/d = EAST
		var/n = 0
		while(src && walking)
			step(src, d)
			if(++n == 6)
				n = 0
				d = turn(d, 180)
			sleep(2)

// Ratwood's Moved() comes from Move() (tg's movement code); BYOND has no built-in Moved()
/mob/walker/Move()
	. = ..()
	if(!. || !client)
		return
#ifndef NOSTOP
	animate(client, pixel_x = 0, pixel_y = 0, 2, easing = SINE_EASING)
	client.pixel_x = 0
	client.pixel_y = 0
	client.eye = client.mob
	client.perspective = MOB_PERSPECTIVE
#endif
#ifndef NOCURSOR
	for(var/i in 1 to 4)
		client.mouse_pointer_icon = 'tiles.dmi'
#endif
	// MISC-43: one real change a step, made by 3 sets in the same tick: the client must get 1 message a step
	for(var/i in 1 to 3)
		client.show_popup_menus = !client.show_popup_menus
	steps++
	world.log << "HUDFLASH step [steps] popups [client.show_popup_menus]"

/mob/walker
	var/walking = 1
	var/steps = 0

/mob/walker/verb/stopwalk()
	set hidden = 1
	walking = 0
	world.log << "HUDFLASH stop [steps] popups [client.show_popup_menus]"
