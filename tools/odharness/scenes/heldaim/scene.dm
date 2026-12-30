// Holds a mouse button while the view or objects move under a still pointer. TGMC guns aim at the over_object of the
// last client/MouseDrag(). The driver writes commands to go.txt as "NUMBER WHAT".
// Each call is logged to events_<engine>.txt.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 4
	maxx = 40
	maxy = 12
	maxz = 1
	fps = 20
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/atom/movable/hud
	icon = 'tiles.dmi'
	icon_state = "other"
	name = "hud"
	screen_loc = "8,8"

// Like SS13's click catcher, covers the whole view and catches clicks where there's no visible turf
/atom/movable/catcher
	icon = 'tiles.dmi'
	icon_state = "other"
	name = "catcher"
	mouse_opacity = 2
	screen_loc = "1,1 to 9,9"

/obj/box
	icon = 'tiles.dmi'
	icon_state = "box"
	name = "box"

/mob
	icon = 'tiles.dmi'
	icon_state = "other"
	animate_movement = SLIDE_STEPS

/mob/Login()
	..()
	loc = locate(10, 6, 1)
	client.screen += new /atom/movable/hud
	fdel("events_[ENGINE].txt")
	fdel("go.txt")
	note("ready")
	spawn listen()

/mob/proc/listen()
	var/last
	var/obj/box/box = new(locate(12, 7, 1))
	var/atom/movable/catcher/catcher = new
	while(TRUE)
		sleep(1)
		if(!fexists("go.txt"))
			continue
		var/text = file2text("go.txt")
		if(!text || text == last)
			continue
		last = text
		var/list/words = splittext(text, " ")
		switch(words[2])
			if("east", "west")
				for(var/i in 1 to 5)
					step(src, words[2] == "east" ? EAST : WEST)
					note("at [x],[y]")
					sleep(4)
			if("catcher")
				client.screen += catcher
			if("recoil") // like TGMC guns, moves the view back a tile and returns
				for(var/i in 1 to 6)
					animate(client, pixel_x = -40, time = 1, flags = ANIMATION_RELATIVE)
					animate(pixel_x = 0, time = 2)
					sleep(3)
			if("pan")
				client.pixel_x = 64
			if("start")
				client.pixel_x = 0
				client.screen -= catcher
				client.dragged_from = null
				loc = locate(10, 6, 1)
				box.loc = locate(12, 7, 1)
			if("edge")
				loc = locate(35, 6, 1)
			if("box") // moves the box under the pointer and away again
				box.loc = locate(x + 2, y + 1, 1)
				note("box at [box.x],[box.y]")
				sleep(10)
				box.loc = locate(x + 2, y + 3, 1)
				note("box at [box.x],[box.y]")
			if("jump")
				loc = locate(x + 3, y, 1)
				note("at [x],[y]")
		sleep(5)
		note("done [words[1]]")

/proc/note(text)
	text2file("[world.time] [text]", "events_[ENGINE].txt")

/proc/where(atom/A)
	if(!A)
		return "null"
	return isturf(A) ? "[A.x],[A.y]" : "[A.name]"

/client/MouseDown(atom/object, location, control, params)
	note("MouseDown object=[where(object)] loc=[where(location)] control=[control] [params]")

/client/MouseUp(atom/object, location, control, params)
	note("MouseUp object=[where(object)] loc=[where(location)] control=[control] [params]")

// SS13's middle drag aimbot check. Marks the dragged atom, and only a drop clears it
/client/var/atom/dragged_from

/client/MouseDrag(atom/src_object, over_object, src_location, over_location, src_control, over_control, params)
	if(params2list(params)["middle"])
		dragged_from = src_location != over_location ? src_object : null
	note("MouseDrag src=[where(src_object)] over=[where(over_object)] src_loc=[where(src_location)] over_loc=[where(over_location)] control=[src_control] [over_control] [params]")

/client/MouseDrop(atom/src_object, over_object, src_location, over_location, src_control, over_control, params)
	note("MouseDrop src=[where(src_object)] over=[where(over_object)] [params]")

/client/Click(atom/object, location, control, params)
	note("Click object=[where(object)] loc=[where(location)] mark=[where(dragged_from)] [params]")

/client/MouseEntered(atom/object, location, control, params)
	note("MouseEntered object=[where(object)] [params]")
