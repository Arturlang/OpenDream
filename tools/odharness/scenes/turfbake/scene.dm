// DEV-51: turf chunk images (opendream.turf_bake). A room of floors with decal overlays (layer 2.1) and walls; a mob
// between the floor and its decals (layer 2.05); an animated floor; the eye at 12,12, view 7. The case turfbake draws
// each step with the bake on and off and compares the frames pixel by pixel. Verbs:
//   change x y  the turf becomes red      decal x y   a green decal overlay on the turf     wall x y  the wall breaks
//   flickat x y a flick on the turf       paint x y   animate() of the turf's colour          image x y  a client image
//   walk dir    the eye steps (glide)     mobat x y   the mob to x, y
/world
	view = 7
	maxx = 32
	maxy = 32
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye
	area = /area

/area
	icon = null

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/floor/decal/New()
	..()
	overlays += image('tiles.dmi', icon_state = "yellow", layer = 2.1)

/turf/red
	icon = 'tiles.dmi'
	icon_state = "red"

/turf/wall
	icon = 'tiles.dmi'
	icon_state = "purple"
	opacity = 1
	density = 1

/turf/anim
	icon = 'tiles.dmi'
	icon_state = "anim"

/mob/eye
	icon = null

/mob/thing
	icon = 'tiles.dmi'
	icon_state = "blue"
	layer = 2.05

var/made = 0

/mob/eye/Login()
	..()
	loc = locate(12, 12, 1)
	client.fps = 60
	if(!made)
		made = 1
		make()

/proc/make()
	for(var/turf/T in block(locate(4, 4, 1), locate(20, 20, 1)))
		if((T.x + T.y) % 3 == 0)
			new /turf/floor/decal(T)
	for(var/x in 6 to 18)
		new /turf/wall(locate(x, 17, 1))
	// As tg's emissive blockers: an overlay with a colour matrix on its own plane
	for(var/turf/T in block(locate(4, 6, 1), locate(20, 8, 1)))
		var/image/I = image('tiles.dmi', icon_state = "white")
		I.plane = 3
		I.alpha = 128
		I.color = list(0, 0, 0, 0, 0, 0, 0, 0, 0, 0.2, 0.2, 0.6)
		T.overlays += I
	// As tg's tile decals: a coloured see-through overlay on its own layer
	for(var/turf/T in block(locate(4, 10, 1), locate(9, 13, 1)))
		var/image/I = image('tiles.dmi', icon_state = "white", layer = 2.11)
		I.alpha = 110
		I.color = "#3080e0"
		T.overlays += I
	// The same on the floor's own layer: drawn over the opaque floor in the image, so baked
	for(var/turf/T in block(locate(10, 14, 1), locate(13, 15, 1)))
		var/image/I = image('tiles.dmi', icon_state = "white")
		I.alpha = 110
		I.color = "#e08030"
		T.overlays += I
	new /turf/anim(locate(9, 9, 1))
	new /mob/thing(locate(14, 11, 1))

/mob/verb/change(x as num, y as num)
	new /turf/red(locate(x, y, 1))

/mob/verb/decal(x as num, y as num)
	var/turf/T = locate(x, y, 1)
	T.overlays += image('tiles.dmi', icon_state = "green", layer = 2.1)

/mob/verb/wall(x as num, y as num)
	new /turf/floor(locate(x, y, 1))

/mob/verb/flickat(x as num, y as num)
	var/turf/T = locate(x, y, 1)
	flick("red", T)

/mob/verb/paint(x as num, y as num)
	var/turf/T = locate(x, y, 1)
	animate(T, color = "#00FFFF", time = 20)

/mob/verb/image(x as num, y as num)
	var/image/I = image('tiles.dmi', locate(x, y, 1), "cyan", 2.2)
	usr.client.images += I

/mob/verb/walk(dir as num)
	step(src, dir)

/mob/verb/mobat(x as num, y as num)
	for(var/mob/thing/M in world)
		M.loc = locate(x, y, 1)
