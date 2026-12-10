// PERF-14: icons with a colour matrix (no filter) are drawn once into a shared frame; those frames go on atlas pages.
// Rows of sprites with colour matrices: 32x32, 32x48 and 64x64 icons, plain, turned, scaled, offset, half alpha,
// an overlay with its own matrix. The case compares the frame with the atlas on and off (probe coloratlas).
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
	icon = 'ghost.dmi'
	icon_state = "ghost_nodir"

/mob/viewer/Login()
	..()
	loc = locate(5, 5, 1)
	client.fps = 60
	var/list/matrices = list(GREY, INVERT, SWAP, GLOW)
	for(var/i in 1 to 4)
		var/list/m = matrices[i]
		// Plain, offset, half alpha
		var/obj/O = new(locate(i, 9, 1))
		O.icon = 'ghost.dmi'
		O.icon_state = "ghost"
		O.color = m
		O = new(locate(i + 4, 9, 1))
		O.icon = 'helm.dmi'
		O.icon_state = "helm"
		O.color = m
		O.pixel_x = 7
		O.pixel_y = -5
		O = new(locate(i, 8, 1))
		O.icon = 'ghost.dmi'
		O.icon_state = "ghostian"
		O.color = m
		O.alpha = 128
		// Turned and scaled: a smoothed copy of the colour frame
		O = new(locate(i + 4, 8, 1))
		O.icon = 'ghost.dmi'
		O.icon_state = "ghost"
		O.color = m
		O.transform = turn(matrix(), 30 * i)
		O = new(locate(i, 7, 1))
		O.icon = 'tall.dmi'
		O.icon_state = "tall"
		O.color = m
		O = new(locate(i * 2 - 1, 2, 1))
		O.icon = 'conqueror.dmi'
		O.icon_state = "Conqueror Walking"
		O.color = m
		if(i == 4)
			O.transform = matrix() * 0.75
		// An overlay with its own matrix over a plain icon
		O = new(locate(i + 4, 6, 1))
		O.icon = 'ghost.dmi'
		O.icon_state = "ghost_nodir"
		var/mutable_appearance/over = new()
		over.icon = 'helm.dmi'
		over.icon_state = "helm"
		over.color = matrices[(i % 4) + 1]
		O.overlays += over
