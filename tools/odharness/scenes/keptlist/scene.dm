// For the map's kept sprite list, which uses 8x8 chunks. The keptlist case runs every act below. -D SIDE uses SIDE_MAP.
// The eye at 16,16,2 sees tiles 9 to 23, including a 3x3 hole to level 1, an area with an icon and a plane master.
// -D EMPTYMASTER: also adds an empty plane 6 whose "*" target is shown by a relay (the drawcuts case)

/world
	view = 7
	maxx = 32
	maxy = 32
	maxz = 2
	fps = 20
	turf = /turf/floor
	mob = /mob/eye
	area = /area
#ifdef SIDE
	map_format = SIDE_MAP
#endif

/area/tinted
	icon = 'tiles.dmi'
	icon_state = "cyan"
	layer = 5
	alpha = 60

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/floor/red
	icon_state = "red"

/turf/floor/below
	icon_state = "yellow"
	plane = -5

/turf/wall
	icon = 'tiles.dmi'
	icon_state = "purple"
	opacity = 1
	density = 1

/turf/hole
	icon = null

/turf/hole/New()
	..()
	vis_contents += locate(x, y, 1)

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "blue"
	transform = matrix(0.5, 0, 0, 0, 0.5, 0)

/obj/walker
	icon = 'tiles.dmi'
	icon_state = "white"
	transform = matrix(0.7, 0, 0, 0, 0.7, 0)
	layer = 4

/obj/shower // Shows an atom that is moved and changed elsewhere
	vis_flags = 0

/particles/dots
	icon = 'tiles.dmi'
	icon_state = "white"
	width = 64
	height = 64
	count = 5
	spawning = 1
	lifespan = 10
	velocity = list(0, 1)

/obj/master
	plane = 5
	screen_loc = "CENTER"
	appearance_flags = PLANE_MASTER

/obj/button
	icon = 'tiles.dmi'
	icon_state = "blue"
	screen_loc = "2,2"

/obj/master/empty
	plane = 6
	render_target = "*empty"

/obj/relay
	plane = 7
	screen_loc = "CENTER"
	render_source = "*empty"

/mob/eye
	icon = null

var/made = 0
var/mob/eye/viewer
var/list/crates = list()
var/obj/walker/walker
var/obj/walker/below
var/obj/master/master
var/obj/button/button
var/obj/crate/shown
var/image/onturf
var/image/onobj

/mob/eye/Login()
	..()
	loc = locate(16, 16, 2)
	client.fps = 60
	viewer = src
	if(!made)
		made = 1
		make()
	client.screen += master
	client.screen += button
#ifdef EMPTYMASTER
	client.screen += new /obj/master/empty
	client.screen += new /obj/relay
#endif

/proc/layered(state, layer)
	return image('tiles.dmi', icon_state = state, layer = layer)

/proc/crate(x, y, z = 2)
	var/obj/crate/C = new(locate(x, y, z))
	C.overlays += layered("green", 3.1)
	crates["[x],[y],[z]"] = C
	return C

/proc/make()
	for(var/turf/T in block(locate(4, 4, 2), locate(28, 28, 2)))
		if((T.x + T.y) % 3 == 0)
			T.overlays += layered("yellow", 2.1)
	for(var/x in 11 to 14)
		new /turf/wall(locate(x, 21, 2))
	for(var/turf/T in block(locate(4, 4, 1), locate(28, 28, 1)))
		new /turf/floor/below(T)
	for(var/turf/T in block(locate(18, 11, 2), locate(20, 13, 2)))
		new /turf/hole(T)
	var/area/tinted/A = new
	for(var/turf/T in block(locate(9, 9, 2), locate(12, 11, 2)))
		A.contents += T
	for(var/x in 9 to 23 step 2)
		for(var/y in list(9, 13, 15, 16, 17, 19, 23))
			if(!istype(locate(x, y, 2), /turf/hole))
				crate(x, y)
	crate(19, 12, 1)
	master = new
	button = new
	for(var/x in 14 to 17)
		var/obj/crate/C = crate(x, 18)
		C.plane = 5
	walker = new(locate(14, 14, 2))
	below = new(locate(18, 11, 1))
	world.log << "KEPTLIST made"

/proc/at(x, y, z = 2)
	return crates["[x],[y],[z]"]

/mob/verb/act(name as text)
	set hidden = 1
	var/obj/crate/C = at(15, 15)
	var/turf/T = locate(16, 14, 2)
	switch(name)
		if("look")
			C.icon_state = "red"
		if("colour")
			C.color = "#FF8080"
		if("layer")
			C.layer = 2.05
		if("overlayadd")
			C.overlays += layered("cyan", 3.2)
		if("overlaycut")
			C.overlays.Cut()
		if("turflook")
			T.icon_state = "green"
		if("turfoverlay")
			T.overlays += layered("purple", 2.2)
		if("turfnew")
			new /turf/floor/red(locate(15, 16, 2))
		if("wallbreak")
			new /turf/floor(locate(12, 21, 2))
		if("walkeast")
			for(var/i in 1 to 4)
				step(walker, EAST)
				sleep(2)
		if("walknorth")
			for(var/i in 1 to 4)
				step(walker, NORTH)
				sleep(2)
		if("jump")
			at(9, 9).loc = locate(22, 22, 2)
		if("belowlook")
			at(19, 12, 1).icon_state = "red"
		if("belowturf")
			new /turf/floor/red(locate(20, 13, 1))
		if("belowwalk")
			for(var/i in 1 to 2)
				step(below, EAST)
				sleep(2)
		if("turfimage")
			onturf = image('tiles.dmi', locate(17, 14, 2), "cyan", 2.3)
			client.images += onturf
		if("turfimageoff")
			client.images -= onturf
		if("objimage")
			onobj = image('tiles.dmi', at(17, 15), "white", 4)
			client.images += onobj
		if("objimageoff")
			client.images -= onobj
		if("master")
			master.alpha = 128
		if("mastergone")
			client.screen -= master
		if("masterback")
			client.screen += master
		if("plane")
			at(14, 18).plane = 0
		if("fill")
			at(13, 17).plane = 6
		if("unfill")
			at(13, 17).plane = 0
		if("turfanim")
			animate(locate(18, 16, 2), color = "#00FFFF", time = 3)
		if("objanim")
			animate(at(19, 15), pixel_x = 12, alpha = 120, time = 3)
		if("turfflick")
			flick("red", locate(13, 14, 2))
		if("objflick")
			flick("white", at(13, 15))
		if("hide")
			at(11, 15).invisibility = 10
		if("seehidden")
			see_invisible = 10
		if("seenormal")
			see_invisible = 0
		if("wall")
			new /turf/wall(locate(14, 16, 2))
			new /turf/wall(locate(14, 17, 2))
		if("seeturfs")
			sight |= SEE_TURFS
		if("seeall")
			sight |= SEE_OBJS
		if("seeless")
			sight = 0
		if("area")
			var/area/tinted/A = locate(/area/tinted) in world
			A.icon_state = "red"
		if("areagrow")
			var/area/tinted/A = locate(/area/tinted) in world
			A.contents += locate(13, 12, 2)
		if("del")
			del(at(17, 17))
		if("new")
			crate(17, 14)
		if("group")
			at(21, 15).appearance_flags = KEEP_TOGETHER
		if("target")
			at(21, 17).render_target = "crate"
		if("maptext")
			at(11, 17).maptext = "abc"
		if("many")
			for(var/k in crates)
				var/obj/O = crates[k]
				if(O)
					O.pixel_x = O.x % 3
		if("particles")
			at(19, 17).particles = new /particles/dots
		if("particlesoff")
			at(19, 17).particles = null
		if("visadd")
			shown = new(null)
			shown.pixel_y = 10
			at(9, 17).vis_contents += shown
		if("vislook")
			shown.icon_state = "red"
		if("visanim")
			animate(shown, pixel_x = 10, time = 3)
		if("visimage")
			onobj = image('tiles.dmi', shown, "white", 4)
			client.images += onobj
		if("visimageoff")
			client.images -= onobj
		if("viscut")
			at(9, 17).vis_contents.Cut()
		if("buttonlook")
			button.icon_state = "red"
		if("buttonmove")
			button.screen_loc = "3:8,2 to 5:8,2"
		if("buttonanim")
			animate(button, alpha = 60, time = 3)
		if("buttonhide")
			button.invisibility = 50
		if("buttonshow")
			button.invisibility = 0
		if("buttonimage")
			onobj = image('tiles.dmi', button, "white", 4)
			client.images += onobj
		if("buttonimageoff")
			client.images -= onobj
		if("buttonwide") // Makes the map larger than the view
			button.screen_loc = "WEST-2,2"
		if("eyeoff")
			loc = null
		if("buttonoff") // While the eye is nowhere
			button.icon_state = "green"
			button.screen_loc = "4,4"
		if("eyeback")
			loc = locate(16, 16, 2)
		if("belowanim")
			animate(locate(18, 12, 1), color = "#00FFFF", time = 3)
		if("belowobjanim")
			animate(at(19, 12, 1), pixel_x = 12, time = 3)
		if("belownew")
			crate(18, 13, 1)
		if("belowdel")
			del(at(18, 13, 1))
		if("edgeholes") // Things below that are drawn far from their tile, along the view's edges
			for(var/turf/T in block(locate(3, 13, 2), locate(29, 13, 2)))
				if(!istype(T, /turf/hole))
					new /turf/hole(T)
			for(var/x in 3 to 29)
				var/obj/crate/C = new(locate(x, 13, 1))
				C.pixel_x = x % 2 ? -29 : 29
		if("boxless") // Nothing but maptext, inside and outside the view
			for(var/x in 3 to 29 step 2)
				var/obj/O = new(locate(x, 16, 2))
				O.maptext = "m"
		if("ungroup")
			at(21, 15).appearance_flags = 0
		if("crossout") // Out of the view and back, over chunk borders
			walker.loc = locate(22, 14, 2)
			for(var/i in 1 to 4)
				step(walker, EAST)
				sleep(2)
		if("crossin")
			for(var/i in 1 to 5)
				step(walker, WEST)
				sleep(2)
		if("faraway")
			at(9, 13).loc = locate(4, 4, 1)
		if("animstop")
			var/obj/O = at(19, 19)
			animate(O, pixel_y = 8, time = 5, loop = -1)
			sleep(4)
			animate(O)
		if("eyeeast")
			for(var/i in 1 to 3)
				step(src, EAST)
				sleep(2)
		if("eyewest")
			for(var/i in 1 to 3)
				step(src, WEST)
				sleep(2)
		if("rays") // Turfs behind the wall at 14,16 are now hidden
			od_light_plane(10, 0.01)
			od_sight_rays(1)
		if("hiddenturf")
			new /turf/floor/red(locate(11, 16, 2))
		if("hiddenarea")
			var/area/tinted/A = locate(/area/tinted) in world
			A.contents += locate(12, 16, 2)
		if("dimopen")
			new /turf/floor(locate(14, 16, 2))
		if("dimeast")
			for(var/i in 1 to 3)
				step(src, EAST)
				sleep(2)
		if("raysoff")
			od_sight_rays(0)
		if("down")
			loc = locate(16, 16, 1)
		if("up")
			loc = locate(16, 16, 2)
		else
			world.log << "KEPTLIST no act [name]"
			return
	world.log << "KEPTLIST did [name]"
