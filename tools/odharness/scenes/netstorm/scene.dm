// MISC-21: many explosions at once, as TGMC's (code/controllers/subsystem/explosions.dm, temp_visual/explosion).
// Each explosion: a new obj with a turned overlay image (a new look each), a particle holder in its vis_contents,
// a flick(), an alpha fade animate(), for each client a sound and a camera shake (shake_camera: 6 animate() steps
// on the client); it pushes a nearby item one step; deleted after 2.5 s.
// Verb storm N: N explosions each tick (0 stops). Verb chat N: N output() lines each tick.
#define SECONDS *10

/world
	view = 7
	maxx = 31
	maxy = 31
	maxz = 1
	turf = /turf/floor
	fps = 20

var/storm = 0
var/chat = 0
var/booms = 0
var/list/items = list()

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/Login()
	..()
#ifdef AUTOSTORM
	// PERF-10 BYOND reference: no verbs needed. 100 frames a second, the storm 3 s after login.
	client.fps = 100
	spawn(3 SECONDS)
		global.storm = 30
#endif
	loc = locate(16, 16, 1)

/mob/verb/storm(n as num)
	global.storm = n

/mob/verb/chat(n as num)
	global.chat = n

// PERF-10: the client's frame rate (0: world.fps, 20)
/mob/verb/cfps(n as num)
	usr.client.fps = n

var/fx = 0
/mob/verb/fx(n as num)
	global.fx = n

var/sounds = 0

// One sound with x = -N, to time a sound from the verb to the client
/mob/verb/beep(n as num)
	var/sound/S = sound('boom.wav', volume = 5)
	S.x = -n
	usr << S

// A new obj with a new look: the client draws it when the look comes (reliable, behind the other messages)
var/marks = 0
/mob/verb/mark()
	marks++
	var/obj/O = new /obj/item(locate(15, 16, 1))
	O.name = "mark[marks]"
	O.color = rgb(marks % 256, 128, 255 - marks % 256)

/particles/boom
	icon = 'smoke.dmi'
	icon_state = "smoke5"
	width = 200
	height = 200
	count = 20
	spawning = 10
	lifespan = 10
	fade = 5
	velocity = generator("circle", 10, 20)
	scale = 0.5

/obj/effect/particle_holder
	mouse_opacity = 0
	layer = 4.1
	vis_flags = VIS_INHERIT_PLANE
	appearance_flags = KEEP_APART|TILE_BOUND

/obj/effect/particle_holder/New(loc, atom/movable/attached)
	..()
	particles = new /particles/boom
	attached.vis_contents += src

/obj/item
	icon = 'debris.dmi'
	icon_state = "rock"

/obj/effect/boom
	icon = 'smoke.dmi'
	icon_state = "smoke5"
	layer = 5

/obj/effect/boom/New(loc)
	..()
	var/image/I = image('smoke.dmi', src, "smoke5", 10, -16, -16)
	var/matrix/M = matrix()
	M.Turn(rand(0, 359))
	I.transform = M
	overlays += I
	// Particles only with verb fx 1: 1500 live systems hold the client at 5 frames a second (not a network cost)
	var/obj/effect/particle_holder/P = fx ? new(null, src) : null
	flick("smoke5", src)
	animate(src, alpha = 0, time = 2 SECONDS)
	for(var/client/C)
		// x: the sound's number, so the case can count them and see their order (test clients have no sound)
		var/sound/S = sound('boom.wav', volume = 5)
		sounds++
		S.x = sounds
		C << S
		shake(C)
	var/obj/item/thing = pick(items)
	step(thing, pick(NORTH, SOUTH, EAST, WEST))
	spawn(2.5 SECONDS)
		if(P)
			vis_contents -= P
			del(P)
		del(src)

// PERF-10: N still explosions in fixed places (no random): turned overlays, a third at alpha 150. For draw counts and
// pictures that can be compared.
/obj/effect/still
	icon = 'smoke.dmi'
	icon_state = "smoke5"
	layer = 5

/mob/verb/still(n as num)
	for(var/obj/effect/still/S in world)
		del(S)
	for(var/i in 1 to n)
		var/obj/effect/still/S = new(locate(10 + i % 5 * 3, 10 + round(i / 5) % 5 * 3, 1))
		S.pixel_x = i % 7 - 3
		var/image/I = image('smoke.dmi', S, "smoke5", 10, -16, -16)
		var/matrix/M = matrix()
		M.Turn(i * 37 % 360)
		I.transform = M
		S.overlays += I
		if(i % 3 == 0)
			S.alpha = 150

// PERF-10: the first N still explosions fade out and in without end
/mob/verb/pulse(n as num)
	for(var/obj/effect/still/S in world)
		if(n-- <= 0)
			break
		animate(S, alpha = 100, time = 10, loop = -1)
		animate(alpha = 255, time = 10)

/proc/shake(client/C)
	for(var/i in 0 to 5)
		if(i == 0)
			animate(C, pixel_x = rand(-4, 4), pixel_y = rand(-4, 4), time = 1)
		else
			animate(pixel_x = rand(-4, 4), pixel_y = rand(-4, 4), time = 1)
	animate(pixel_x = 0, pixel_y = 0, time = 1)

/world/New()
	..()
	for(var/i in 1 to 200)
		items += new /obj/item(locate(rand(1, world.maxx), rand(1, world.maxy), 1))
	spawn(1)
		while(TRUE)
			for(var/i in 1 to storm)
				booms++
				new /obj/effect/boom(locate(rand(9, 23), rand(9, 23), 1))
			for(var/i in 1 to chat)
				world << "<span class='warning'>The grenade explodes! [booms] [i]</span>"
			sleep(world.tick_lag)

// MISC-29: a sound whose file the client does not have yet, then a stop of its channel in the same tick. The play
// waits for the file; it must not play after the stop.
// MISC-16: a prompt of this server that is open when the client leaves must close
/mob/verb/ask()
	set waitfor = FALSE
	alert(usr, "Old prompt", "R1")

/mob/verb/voidtest()
	usr << sound('late.wav', channel = 5)
	usr << sound(null, channel = 5)
