// CLICK-31 (TGMC: "zombies when horizontal have weird click hitboxes"). A human-like 32x32 body (not symmetric) in
// ways TGMC draws mobs: lying (a turn of 90 or 270 with pixel_y -6, set at once or by animate as TGMC's
// update_transform), KEEP_TOGETHER or not, with an overlay, scaled, flipped, standing. Player at 5,8, view 5 (352 px):
// tile x,y is drawn at left x*32, top (13-y)*32.
//   A 2,10 KT turn 90 pixel_y -6   B 4,10 KT turn 270 pixel_y -6   C 6,10 turn 90 (not KT)
//   D 8,10 KT, an overlay, animate turn 90 + pixel_y -6 (PARALLEL, 2 ticks)
//   E 2,6 KT scale 1.5   F 4,6 KT flipped   G 6,6 KT standing   H 8,6 animate turn 270 (not KT)
/world
	view = 5
	maxx = 15
	maxy = 15
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/player/Login()
	..()
	loc = locate(5, 8, 1)
	client.fps = 60

/mob/body
	icon = 'body.dmi'
	icon_state = "body"
	appearance_flags = TILE_BOUND | PIXEL_SCALE | KEEP_TOGETHER

/mob/body/plain
	appearance_flags = TILE_BOUND | PIXEL_SCALE

/proc/body(type, x, y, name)
	var/mob/body/M = new type(locate(x, y, 1))
	M.name = name
	return M

/world/New()
	..()
	var/matrix/m
	var/mob/body/M = body(/mob/body, 2, 10, "A")
	m = matrix()
	m.Turn(90)
	M.transform = m
	M.pixel_y = -6
	M = body(/mob/body, 4, 10, "B")
	m = matrix()
	m.Turn(270)
	M.transform = m
	M.pixel_y = -6
	M = body(/mob/body/plain, 6, 10, "C")
	m = matrix()
	m.Turn(90)
	M.transform = m
	M = body(/mob/body, 8, 10, "D")
	var/image/hat = image('body.dmi', icon_state = "body")
	hat.pixel_x = 3
	M.overlays += hat
	m = matrix()
	m.Turn(90)
	animate(M, transform = m, pixel_y = -6, time = 2, easing = EASE_IN | EASE_OUT, flags = ANIMATION_PARALLEL)
	M = body(/mob/body, 2, 6, "E")
	M.transform = matrix() * 1.5
	M = body(/mob/body, 4, 6, "F")
	M.transform = matrix(-1, 0, 0, 0, 1, 0)
	M = body(/mob/body, 6, 6, "G")
	// I, J: an overlay far to one side (the group's box not round the icon), lying 90 / 270
	M = body(/mob/body, 2, 8, "I")
	var/image/far = image('body.dmi', icon_state = "body")
	far.pixel_x = 20
	far.pixel_y = 10
	M.overlays += far
	m = matrix()
	m.Turn(90)
	M.transform = m
	M = body(/mob/body, 8, 8, "J")
	M.overlays += far
	m = matrix()
	m.Turn(270)
	M.transform = m
	M = body(/mob/body/plain, 8, 6, "H")
	m = matrix()
	m.Turn(270)
	animate(M, transform = m, time = 2, flags = ANIMATION_PARALLEL)
