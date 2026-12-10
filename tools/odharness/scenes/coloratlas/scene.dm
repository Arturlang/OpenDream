// PERF-14: icons with a colour matrix (no filter) are drawn once into a shared frame; those frames go on atlas pages,
// and icon files share atlas textures. Rows of sprites with colour matrices: 32x32, 32x48 and 64x64 icons, plain,
// turned, scaled, offset, half alpha, an overlay with its own matrix. Verb "copies": the same objects again from
// copies of the icon files (the same bytes; they load anew, so a test can load them with the atlas off).
#define GREY list(0.3,0.3,0.3, 0.59,0.59,0.59, 0.11,0.11,0.11)
#define INVERT list(-1,0,0, 0,-1,0, 0,0,-1, 1,1,1)
#define SWAP list(0,1,0, 0,0,1, 1,0,0)
#define GLOW list(0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,1, 1,1,1,0)

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/viewer

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/viewer
	icon = 'tiles.dmi'
	icon_state = "white"

/mob/viewer/Login()
	..()
	loc = locate(5, 5, 1)
	client.fps = 60
	make_objs(FALSE)

/mob/verb/copies()
	for(var/obj/O in world)
		del(O)
	make_objs(TRUE)

/proc/icon_of(name, copy)
	switch(name)
		if("ghost")
			return copy ? 'ghost_b.dmi' : 'ghost.dmi'
		if("helm")
			return copy ? 'helm_b.dmi' : 'helm.dmi'
		if("tall")
			return copy ? 'tall_b.dmi' : 'tall.dmi'
	return copy ? 'conqueror_b.dmi' : 'conqueror.dmi'

/proc/make_objs(copy)
	var/list/matrices = list(GREY, INVERT, SWAP, GLOW)
	for(var/i in 1 to 4)
		var/list/m = matrices[i]
		// Plain, offset, half alpha
		var/obj/O = new(locate(i, 9, 1))
		O.icon = icon_of("ghost", copy)
		O.icon_state = "ghost"
		O.color = m
		O = new(locate(i + 4, 9, 1))
		O.icon = icon_of("helm", copy)
		O.icon_state = "helm"
		O.color = m
		O.pixel_x = 7
		O.pixel_y = -5
		O = new(locate(i, 8, 1))
		O.icon = icon_of("ghost", copy)
		O.icon_state = "ghostian"
		O.color = m
		O.alpha = 128
		// Turned and scaled: a smoothed copy of the colour frame
		O = new(locate(i + 4, 8, 1))
		O.icon = icon_of("ghost", copy)
		O.icon_state = "ghost"
		O.color = m
		O.transform = turn(matrix(), 30 * i)
		O = new(locate(i, 7, 1))
		O.icon = icon_of("tall", copy)
		O.icon_state = "tall"
		O.color = m
		O = new(locate(i * 2 - 1, 2, 1))
		O.icon = icon_of("conqueror", copy)
		O.icon_state = "Conqueror Walking"
		O.color = m
		if(i == 4)
			O.transform = matrix() * 0.75
		// Plain icons, and an overlay with its own matrix over one
		O = new(locate(i + 4, 6, 1))
		O.icon = icon_of("ghost", copy)
		O.icon_state = "ghost_nodir"
		var/mutable_appearance/over = new()
		over.icon = icon_of("helm", copy)
		over.icon_state = "helm"
		over.color = matrices[(i % 4) + 1]
		O.overlays += over
		O = new(locate(i, 6, 1))
		O.icon = icon_of("tall", copy)
		O.icon_state = "tall"
