// /tg/ projectile flight (code/modules/projectiles/projectile.dm, process_movement): 20 fps, 20 px a tick. Each tick
// the bullet steps to the next turf, sets pixel_x/y back by a tile, and glides to its place in the new turf with
// animate(pixel_x, pixel_y, ANIMATION_PARALLEL | ANIMATION_CONTINUE), a part of a tick for each turf crossed.
// animate_movement = NO_STEPS. Two bullets fly at a time, so animate() calls of other objects come between.
// G12 (playtest 2026-12-05): projectiles move weirdly and not straight.
#define ICON_SIZE 32

/world
	view = 7
#ifdef WALK // The view only follows the player if the map is larger than the view
	maxx = 40
	maxy = 25
#else
	maxx = 15
	maxy = 15
#endif
	maxz = 1
	fps = 20

/turf
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/obj/bullet
	name = "bullet"
	icon = 'tiles.dmi'
	icon_state = "bullet"
	animate_movement = NO_STEPS
	var/angle = 0
	var/vx = 0
	var/vy = 0
	var/range = 10
	var/moved_last_tile = 0
	var/deleting = FALSE

/obj/bullet/proc/fire(new_angle)
	angle = new_angle
	transform = transform.Turn(angle)
	vx = sin(angle)
	vy = cos(angle)

/obj/bullet/proc/process_movement(pixels_to_move)
	var/total = pixels_to_move
	while(pixels_to_move > 0 && !deleting)
		var/px = pixel_x + ICON_SIZE / 2
		if(px > ICON_SIZE)
			px = px % ICON_SIZE
		var/py = pixel_y + ICON_SIZE / 2
		if(py > ICON_SIZE)
			py = py % ICON_SIZE
		var/to_border = 1e9
		var/x_to_border = 1e9
		var/y_to_border = 1e9
		if(vx)
			x_to_border = ((vx > 0 ? ICON_SIZE : 0) - px) / vx
			to_border = x_to_border
		if(vy)
			y_to_border = ((vy > 0 ? ICON_SIZE : 0) - py) / vy
			to_border = min(to_border, y_to_border)
		var/dist = min(to_border, pixels_to_move)
		var/x_shift = dist >= x_to_border ? sign(vx) : 0
		var/y_shift = dist >= y_to_border ? sign(vy) : 0
		var/entry_x = pixel_x + vx * dist - x_shift * ICON_SIZE
		var/entry_y = pixel_y + vy * dist - y_shift * ICON_SIZE
		if(x_shift || y_shift)
			var/turf/T = locate(x + x_shift, y + y_shift, z)
			if(!T)
				del(src)
				return
			step_towards(src, T)
		moved_last_tile += dist
		if(moved_last_tile >= ICON_SIZE)
			moved_last_tile -= ICON_SIZE
			if(--range <= 0)
				deleting = TRUE
				if(x_shift || y_shift)
					pixel_x -= x_shift * ICON_SIZE
					pixel_y -= y_shift * ICON_SIZE
				animate(src, pixel_x = entry_x, pixel_y = entry_y, time = world.tick_lag * dist / total, flags = ANIMATION_PARALLEL | ANIMATION_CONTINUE)
				animate(alpha = 0, time = 0, flags = ANIMATION_CONTINUE)
				spawn(world.tick_lag)
					del(src)
				return
		pixels_to_move -= dist
		pixel_x -= x_shift * ICON_SIZE
		pixel_y -= y_shift * ICON_SIZE
		animate(src, pixel_x = entry_x, pixel_y = entry_y, time = world.tick_lag * dist / total, flags = ANIMATION_PARALLEL | ANIMATION_CONTINUE)

var/list/bullets = list()

/proc/fire_one(turf/from, angle)
	var/obj/bullet/B = new(from)
	B.fire(angle)
	bullets += B
	B.process_movement(1)
	return B

/proc/projectile_loop()
	var/n = 0
	while(TRUE)
		if(n % 10 == 0)
			fire_one(locate(2, 3, 1), 60)
		if(n % 10 == 5)
			fire_one(locate(2, 12, 1), 120)
		n++
		for(var/obj/bullet/B in bullets)
			if(QDELETED_B(B))
				bullets -= B
				continue
			B.process_movement(20)
		sleep(world.tick_lag)

// -D EVEN fires one bullet at a time to check how smoothly it flies. Uses a pistol round or laser (20 px a tick) and a rifle
// round (40 px), each straight east and at an odd angle. With -D WALK the player walks up and down in the meantime.
/proc/even_loop()
	while(TRUE)
		for(var/list/shot in list(list(90, 20), list(73, 20), list(90, 40), list(73, 40)))
			var/obj/bullet/B = fire_one(locate(world.maxx > 15 ? 14 : 2, world.maxx > 15 ? 9 : 5, 1), shot[1])
			while(!QDELETED_B(B))
				sleep(world.tick_lag)
				if(!QDELETED_B(B))
					B.process_movement(shot[2])
			sleep(3)

/mob/proc/walk_loop()
	glide_size = 6.4
	while(TRUE)
		for(var/d in list(EAST, WEST))
			for(var/i in 1 to 6)
				step(src, d)
				sleep(2.5)

/proc/QDELETED_B(obj/bullet/B)
	return !B || B.deleting || !B.loc

// -D CHAIN: two animate() calls with PARALLEL | CONTINUE on one object in one tick, every 3 s. Chained, the dot
// goes right in 1 s, then up in 1 s; in parallel it goes up and right at once.
/proc/chain_loop()
	var/obj/bullet/B = new(locate(5, 7, 1))
	while(TRUE)
		B.pixel_x = 0
		B.pixel_y = 0
		animate(B, pixel_x = 64, time = 10, flags = ANIMATION_PARALLEL | ANIMATION_CONTINUE)
		animate(B, pixel_y = 64, time = 10, flags = ANIMATION_PARALLEL | ANIMATION_CONTINUE)
		sleep(30)

/mob/Login()
	..()
	client.fps = 100
#ifdef WALK
	loc = locate(17, 12, 1)
#else
	loc = locate(8, 8, 1)
#endif
	var/static/started = FALSE
	if(!started)
		started = TRUE
		spawn(10)
#ifdef CHAIN
			chain_loop()
#elif defined(EVEN)
#ifdef WALK
			spawn(0)
				walk_loop()
#endif
			even_loop()
#else
			projectile_loop()
#endif
