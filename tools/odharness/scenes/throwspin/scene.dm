// ANIM-29: a thrown item, as /tg/ throws it (throw_at + SSthrowing): SpinAnimation(5, 1) (three 120 degree transform
// steps of 5/3 ds, ANIMATION_PARALLEL, loop 1) and a step each tick with glide_size DELAY_TO_GLIDE_SIZE(1 / speed).
// The user: "the item disappears for a moment during the animation". World fps 20 as tg. Item: the green crate state.
// Verb toss SPEED: thrown from 3,5 to 15,5 (12 tiles); then it lies there; next toss starts back at 3,5.
#define ICON_SIZE_ALL 32

/world
	view = "17x9"
	maxx = 20
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/player
	icon = null

/mob/player/Login()
	..()
	loc = locate(9, 5, 1)
	client.fps = 60
	if(!item)
		item = new /obj/item(locate(3, 5, 1))

var/obj/item/item

/obj/item
	icon = 'tiles.dmi'
	icon_state = "crate"

// tg's do_spin_animation (visual_effects.dm)
/atom/proc/do_spin_animation(speed = 10, loops = -1, segments = 3, angle = 120, parallel = TRUE)
	var/list/matrices = list()
	for(var/i in 1 to segments-1)
		var/matrix/segment_matrix = matrix(transform)
		segment_matrix.Turn(angle*i)
		matrices += segment_matrix
	var/matrix/last = matrix(transform)
	matrices += last
	speed /= segments
	if(parallel)
		animate(src, transform = matrices[1], time = speed, loop = loops, flags = ANIMATION_PARALLEL)
	else
		animate(src, transform = matrices[1], time = speed, loop = loops)
	for(var/i in 2 to segments)
		animate(transform = matrices[i], time = speed)

/proc/delay_to_glide(delay)
	return clamp(ICON_SIZE_ALL / max(delay / world.tick_lag, 1), 1, 32)

// Parts of a toss alone: the spin in place (PARALLEL or not), the flight with no spin
/mob/verb/spin(parallel as num)
	set hidden = 1
	item.loc = locate(3, 5, 1)
	sleep(5)
	world.log << "THROWSPIN start"
	item.do_spin_animation(5, 1, 3, 120, parallel)

/mob/verb/slide(speed as num)
	set hidden = 1
	item.loc = locate(3, 5, 1)
	sleep(5)
	world.log << "THROWSPIN start"
	var/glide = delay_to_glide(1 / speed)
	for(var/i in 1 to 12)
		sleep(world.tick_lag)
		item.Move(get_step(item, EAST), EAST, glide)

// Variants: parallel 0/1; glide 0 (Move with no glide size: the atom's own) or 1 (as tg)
/mob/verb/tossv(parallel as num, glidearg as num)
	set hidden = 1
	item.loc = locate(3, 5, 1)
	sleep(5)
	world.log << "THROWSPIN start"
	item.do_spin_animation(5, 1, 3, 120, parallel)
	for(var/i in 1 to 12)
		sleep(world.tick_lag)
		if(glidearg)
			item.Move(get_step(item, EAST), EAST, 32)
		else
			item.Move(get_step(item, EAST), EAST)

// The same toss with the item already facing the way it flies (no look change at the first step)
/mob/verb/tosseast(speed as num)
	set hidden = 1
	item.dir = EAST
	toss(speed)

/mob/verb/toss(speed as num)
	set hidden = 1
	item.loc = locate(3, 5, 1)
	sleep(5)
	world.log << "THROWSPIN start"
	item.do_spin_animation(5, 1)
	var/glide = delay_to_glide(1 / speed)
	var/moved = 0
	// SSthrowing: tiles a tick from the time since the start (speed tiles a decisecond)
	var/start = world.time
	while(moved < 12)
		sleep(world.tick_lag)
		var/due = min(round((world.time - start + world.tick_lag) * speed), 12)
		while(moved < due)
			item.Move(get_step(item, EAST), EAST, glide)
			moved++
	world.log << "THROWSPIN landed"
