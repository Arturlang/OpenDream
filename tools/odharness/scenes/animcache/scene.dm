// PERF-16: an animating crowd for the sprite list cache (opendream.sprite_cache): the kept sprites' values are made
// again from the animated looks each frame. The client case animcache films the same frames with the cache off and on
// (a frame each, in turns) and compares each tile; and checks that the picture moves with the cache on.
// 9x9 objects (view 5, tiles 6..16 less the edges), each with 2 overlays; by index % 6:
//   0 colour white <-> red   1 alpha 255 <-> 64   2 turn 0 <-> 90   3 pixel_x 0 <-> 8   4 KEEP_TOGETHER, its colour
//   5 a vis_contents item whose pixel_y animates 0 <-> 6
// Each loop takes 4 s.

/world
	view = 5
	maxx = 21
	maxy = 21
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	icon = null

/mob/eye/Login()
	..()
	loc = locate(11, 11, 1)
	client.fps = 60
	if(!made)
		made = 1
		make()

var/made = 0

// The eye walks 2 tiles east and back (n = 1) or stands (n = 0): kept lists move with the view
/mob/var/pacing = 0
/mob/verb/walk(n as num)
	set hidden = 1
	pacing = n
	spawn()
		var/d = EAST
		var/k = 0
		while(pacing)
			step(src, d)
			if(++k == 2)
				k = 0
				d = turn(d, 180)
			sleep(2)

/obj/ac
	icon = 'tiles.dmi'
	icon_state = "white"

/proc/make()
	var/i = 0
	for(var/y in 7 to 15)
		for(var/x in 7 to 15)
			var/obj/ac/O = new(locate(x, y, 1))
			var/image/A = image('tiles.dmi', icon_state = "blue", layer = -1)
			A.transform = matrix(0.5, 0, 0, 0, 0.5, 0)
			O.overlays += A
			var/image/B = image('tiles.dmi', icon_state = "yellow", layer = -2)
			B.transform = matrix(0.25, 0, 8, 0, 0.25, 8)
			O.overlays += B
			switch(i % 6)
				if(0)
					animate(O, color = "#FF0000", time = 20, loop = -1)
					animate(color = "#FFFFFF", time = 20)
				if(1)
					animate(O, alpha = 64, time = 20, loop = -1)
					animate(alpha = 255, time = 20)
				if(2)
					animate(O, transform = turn(matrix(), 90), time = 20, loop = -1)
					animate(transform = matrix(), time = 20)
				if(3)
					animate(O, pixel_x = 8, time = 20, loop = -1)
					animate(pixel_x = 0, time = 20)
				if(4)
					O.appearance_flags = KEEP_TOGETHER
					animate(O, color = "#00FF00", time = 20, loop = -1)
					animate(color = "#FFFFFF", time = 20)
				if(5)
					var/obj/M = new
					M.icon = 'tiles.dmi'
					M.icon_state = "purple"
					M.transform = matrix(0.5, 0, 0, 0, 0.5, 0)
					M.layer = OBJ_LAYER + 1
					O.vis_contents += M
					animate(M, pixel_y = 6, time = 20, loop = -1)
					animate(pixel_y = 0, time = 20)
			i++
	world.log << "ANIMCACHE made [i]"
