// For the kept picture of the static lights. The keptlight case runs every act below in the Cast shadows look.
// Rooms of 10x8 tiles with a door in each wall, lamps of many colours and ranges in them, some off their tile's centre.
// The eye starts at 26,20 on level 2 and sees 19x15 tiles.

/world
	view = "19x15"
	maxx = 64
	maxy = 48
	maxz = 2
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = -6

/turf/wall
	icon = 'tiles.dmi'
	icon_state = "crate"
	plane = -6
	opacity = 1

/obj/lamp
	var/r = 5
	var/c = "#ffffff"

/obj/door
	icon = 'tiles.dmi'
	icon_state = "crate"
	plane = -4
	opacity = 1

/obj/cart
	icon = 'tiles.dmi'
	icon_state = "mob"
	plane = -4
	glide_size = 4

/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"
	mouse_opacity = 0

/atom/movable/screen/plane_master/light
	plane = 10
	blend_mode = BLEND_MULTIPLY

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"
	plane = -4
	glide_size = 3.2

var/made = 0
var/mob/player/viewer
var/list/lamps = list()
var/list/doors = list()
var/obj/cart/cart
var/obj/lamp/dark

/mob/player/Login()
	..()
	loc = locate(26, 20, 2)
	client.fps = 120
	viewer = src
	if(!made)
		made = 1
		make()
	client.screen += new /atom/movable/screen/plane_master/light

/proc/lamp(x, y, z)
	var/obj/lamp/L = new(locate(x, y, z))
	L.r = 3 + (x * 7 + y * 3) % 6
	L.c = pick("#FFE0C0", "#C0D0FF", "#80FF90", "#FF7060")
	var/off = (x + y) % 3 ? 0 : 0.4
	od_set_light(L, L.r, 0.8, L.c, 1, 360, NORTH, off, -off)
	lamps += L
	return L

/proc/make()
	rand_seed(4)
	od_light_plane(10, 0.01)
	for(var/z in 1 to 2)
		for(var/turf/T in block(locate(1, 1, z), locate(64, 48, z)))
			if(T.x % 10 == 1 || T.y % 8 == 1)
				if(T.x % 10 == 6 || T.y % 8 == 5)
					if((T.x + T.y) % 4 == 0)
						doors += new /obj/door(T)
				else
					new /turf/wall(T)
		for(var/x = 4, x <= 64, x += 5)
			for(var/y = 3, y <= 48, y += 4)
				var/turf/T = locate(x, y, z)
				if(!T.opacity)
					lamp(x, y, z)

/proc/glide(atom/movable/A, dir, n, wait = 2.5)
	for(var/i in 1 to n)
		A.loc = get_step(A, dir)
		sleep(wait)

/mob/verb/act(name as text)
	set hidden = 1
	var/obj/lamp/L = lamps[1]
	for(var/obj/lamp/other in lamps)
		if(other.z == viewer.z && get_dist(other, viewer) < get_dist(L, viewer) || L.z != viewer.z)
			L = other
	switch(name)
		if("off")
			od_set_light(L, 0, 0)
		if("on")
			od_set_light(L, L.r, 0.8, L.c)
		if("colour")
			od_set_light(L, L.r, 0.8, "#FF00FF")
		if("range")
			od_set_light(L, 9, 1.4, L.c)
		if("moved")
			L.x += 2
		if("new")
			lamp(viewer.x + 2, viewer.y + 1, viewer.z)
		if("del")
			lamps -= L
			del(L)
		if("blink")
			for(var/i in 1 to 6)
				od_set_light(L, L.r, i % 2 ? 0.2 : 0.8, L.c)
				sleep(1)
		if("wall")
			new /turf/wall(locate(viewer.x + 2, viewer.y, viewer.z))
		if("wallgone")
			new /turf/floor(locate(viewer.x + 2, viewer.y, viewer.z))
		if("open", "close")
			for(var/obj/door/D in doors)
				if(D.z == viewer.z && get_dist(D, viewer) < 10)
					D.opacity = name == "close"
		if("cart")
			cart = new(locate(viewer.x - 5, viewer.y + 2, viewer.z))
			var/obj/lamp/M = new(cart)
			od_set_light(M, 4, 1, "#FFFF80", Holder = cart)
			glide(cart, EAST, 6)
		if("cartgone")
			del(cart)
		if("flicker")
			od_light_anim(L, "pulse", 2, 0.8)
		if("steady")
			od_light_anim(L, null)
		if("dark")
			dark = new(locate(viewer.x - 2, viewer.y, viewer.z))
			od_set_light(dark, 4, -0.6, "#ffffff")
		if("darkgone")
			del(dark)
		if("east")
			glide(viewer, EAST, 6)
		if("west")
			glide(viewer, WEST, 3)
		if("north")
			glide(viewer, NORTH, 5)
		if("diagonal")
			glide(viewer, SOUTHWEST, 4)
		if("jump")
			viewer.loc = locate(48, 30, viewer.z)
		if("near")
			viewer.loc = locate(viewer.x - 3, viewer.y - 2, viewer.z)
		if("down")
			viewer.loc = locate(viewer.x, viewer.y, 1)
		if("up")
			viewer.loc = locate(viewer.x, viewer.y, 2)
		if("viewbig")
			viewer.client.view = "25x19"
		if("viewsmall")
			viewer.client.view = "19x15"
		if("slow")
			viewer.client.fps = 500
			glide(viewer, EAST, 3, 10)
			viewer.client.fps = 120
		if("rays")
			od_sight_rays(1)
		if("torch") // A light that the player carries
			var/obj/lamp/M = new(viewer)
			od_set_light(M, 4, 1, "#FFFF80", Holder = viewer)
		if("walls")
			for(var/i in 1 to 4)
				var/turf/T = new /turf/wall(locate(viewer.x + 1, viewer.y + 2, viewer.z))
				glide(viewer, EAST, 1)
				new /turf/floor(T)
	world.log << "KEPTLIGHT did [name]"
