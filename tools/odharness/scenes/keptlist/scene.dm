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

/obj/master
	plane = 5
	screen_loc = "CENTER"
	appearance_flags = PLANE_MASTER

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
		if("eyeeast")
			for(var/i in 1 to 3)
				step(src, EAST)
				sleep(2)
		if("eyewest")
			for(var/i in 1 to 3)
				step(src, WEST)
				sleep(2)
		if("rays") // Turfs behind the wall at 14,16 are now drawn dim
			od_light_plane(10, 0.01)
			od_sight_rays(1)
		if("dimturf")
			new /turf/floor/red(locate(11, 16, 2))
		if("dimarea")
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
