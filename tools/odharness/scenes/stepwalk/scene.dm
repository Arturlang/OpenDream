// Walking with keys like in /tg/. keyDown and keyUp are instant verbs, a key loop runs once per tick (SSinput), and a tap
// always gives one step. Steps have a move delay of 3 ticks and glide_size 32 / 3, at 20 fps.
// The load verb makes ticks take longer after the key loop, like /tg/'s other subsystems do.
// Keys and steps are logged to events_steps.txt with world.time and the real time (ds).

#define MOVE_DELAY 1.5

/world
	view = 9
	maxx = 200
	maxy = 9
	maxz = 1
	fps = 20
	mob = /mob/walker

/turf
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/walker
	icon = 'tiles.dmi'
	icon_state = "mob"
	glide_size = 32 / 3
	/// Walks between tiles (/tg/'s pixel movement with gravity)
	var/pixel = 0
	var/walking = 0

/client
	var/list/keys_held = list()
	var/list/movement_keys = list("W" = NORTH, "A" = WEST, "S" = SOUTH, "D" = EAST)
	var/intended_direction = 0
	var/next_move_dir_add = 0
	var/next_move_dir_sub = 0
	var/move_delay = 0

var/list/notes = list()
var/day_start = 0

/proc/note(text)
	notes += "[text]\t[num2text(world.time, 12)]\t[num2text(world.timeofday - day_start, 12)]"

/client/proc/calculate_move_dir()
	intended_direction = 0
	for(var/key in keys_held)
		intended_direction |= movement_keys[key]

/client/verb/keyDown(key as text)
	set instant = TRUE
	set hidden = TRUE
	note("down")
	keys_held[key] = world.time
	calculate_move_dir()
	if(!(next_move_dir_sub & movement_keys[key]))
		next_move_dir_add |= movement_keys[key]

/client/verb/keyUp(key as text)
	set instant = TRUE
	set hidden = TRUE
	if(!keys_held[key])
		return
	note("up")
	keys_held -= key
	calculate_move_dir()
	if(!(next_move_dir_add & movement_keys[key]))
		next_move_dir_sub |= movement_keys[key]

/client/proc/key_loop()
	var/dir = intended_direction | next_move_dir_add
	var/mob/walker/M = mob
	if(!dir)
		next_move_dir_sub = 0
	dir &= ~next_move_dir_sub
	if(!dir)
		if(M.pixel && M.walking)
			M.walking = 0
			od_drift_stop(M, 0, 1)
		return
	if(world.time < move_delay)
		return
	next_move_dir_add = next_move_dir_sub = 0
	if(M.pixel)
		if(!M.walking)
			M.walking = 1
			od_drift(M, dir == EAST ? 20 / 3 : -20 / 3, 0, 1)
		return
	move_delay = (move_delay + world.tick_lag > world.time ? move_delay : world.time) + MOVE_DELAY
	step(M, dir)
	note("step")

// 0 is no load, 1 a 95 ms tick every 10 ticks, 2 random ticks of 130 ms (one in three) or 20 ms, 3 a 250 ms tick every 2 s
var/load = 0

/proc/busy_ms(tick)
	switch(load)
		if(1)
			return tick % 10 ? 0 : 95
		if(2)
			return rand(1, 100) <= 30 ? 130 : 20
		if(3)
			return tick % 40 ? 0 : 250
	return 0

/world/New()
	..()
	day_start = world.timeofday
	spawn(1)
		var/tick = 0
		while(1)
			tick++
			for(var/client/C)
				C.key_loop()
			var/start = world.timeofday
			var/ms = busy_ms(tick)
			while((world.timeofday - start) * 100 < ms)
				continue
			sleep(world.tick_lag)

/mob/walker/verb/setload(n as num)
	load = n

/mob/walker/verb/setpixel(n as num)
	pixel = n

/mob/walker/verb/start()
	walking = 0
	od_drift_stop(src)
	loc = locate(5, 5, 1)
	notes = list()

/mob/walker/verb/save()
	fdel("events_steps.txt")
	text2file(jointext(notes, "\n"), "events_steps.txt")

// Changes its look when clicked. The say verb answers with an output().
/obj/button
	icon = 'tiles.dmi'
	icon_state = "mob"
	screen_loc = "2,2"

/obj/button/Click()
	icon_state = icon_state == "mob" ? "bullet" : "mob"

/mob/walker/verb/hello()
	src << "hello"

/mob/walker/Login()
	..()
	client.screen += new /obj/button
	client.fps = 240
	loc = locate(5, 5, 1)
