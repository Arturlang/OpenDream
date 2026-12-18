// PERF-44 follow-up: the client frame cost of an explosion's sound flood and its flying debris.
// Verbs (the test runs them through the probe):
//   burst N: N one-shot sounds in one tick, as /tg/ playsound: channel 0, x/z offsets from the listener, falloff
//   burstfar N: the same, 60 to 90 tiles away (not heard)
//   fly N: N gliding objects, each a step a tick for 3 s (thrown debris); "FLY done" at the end
//   probe X Y: a gliding object at X,Y that walks east 1 tile a tick; "FLY probe" at the start
//   music: a 20 s sound on channel 1024 (as /tg/'s lobby music); few K: K short sounds (a quiet scene)
/world
	view = "15x15"
	maxx = 31
	maxy = 31
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/viewer

/client
	fps = 60

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/viewer
	icon = 'ghost.dmi'
	icon_state = "ghost"

/mob/viewer/Login()
	..()
	loc = locate(16, 16, 1)

/obj/debris
	icon = 'ghost.dmi'
	icon_state = "ghost_red"
	glide_size = 8

/mob/viewer/verb/burst(n as num)
	set hidden = TRUE
	for(var/i in 1 to n)
		var/sound/S = sound('tone44k.wav', channel = 0, volume = 50)
		S.x = rand(-7, 7)
		S.z = rand(-7, 7)
		S.falloff = 5
		src << S
	world.log << "BURST [n]"

/mob/viewer/verb/burstfar(n as num)
	set hidden = TRUE
	for(var/i in 1 to n)
		var/sound/S = sound('tone44k.wav', channel = 0, volume = 50)
		S.x = rand(60, 90)
		S.z = rand(60, 90)
		S.falloff = 5
		src << S
	world.log << "BURSTFAR [n]"

/mob/viewer/verb/burstatom(n as num)
	set hidden = TRUE
	var/list/made = list()
	for(var/i in 1 to n)
		made += new /obj/debris(locate(rand(2, 30), rand(2, 30), 1))
	sleep(5)
	for(var/obj/debris/D in made)
		var/sound/S = sound('tone44k.wav', channel = 0, volume = 50)
		S.atom = D
		S.falloff = 5
		src << S
	world.log << "BURSTATOM [n]"
	sleep(40)
	for(var/obj/debris/D in made)
		D.loc = null

/mob/viewer/verb/music()
	set hidden = TRUE
	src << sound('long8k.wav', channel = 1024, volume = 50)
	world.log << "MUSIC"

/mob/viewer/verb/few(k as num)
	set hidden = TRUE
	for(var/i in 1 to k)
		var/sound/S = sound('tone44k.wav', channel = 0, volume = 50)
		S.x = rand(-3, 3)
		S.z = rand(-3, 3)
		src << S
	world.log << "FEW [k]"

/mob/viewer/verb/stopall()
	set hidden = TRUE
	src << sound(null)

/mob/viewer/verb/fly(n as num)
	set hidden = TRUE
	var/list/flying = list()
	for(var/i in 1 to n)
		var/obj/debris/D = new(locate(rand(2, 30), rand(2, 30), 1))
		D.dir = pick(NORTH, SOUTH, EAST, WEST, NORTHEAST, NORTHWEST, SOUTHEAST, SOUTHWEST)
		flying += D
	world.log << "FLY start [n]"
	for(var/t in 1 to 60)
		for(var/obj/debris/D in flying)
			if(!step(D, D.dir))
				D.dir = turn(D.dir, 180)
		sleep(1)
	for(var/obj/debris/D in flying)
		qdel_debris(D)
	world.log << "FLY done"

/proc/qdel_debris(obj/debris/D)
	D.loc = null

/mob/viewer/verb/probe(x as num, y as num)
	set hidden = TRUE
	var/obj/debris/D = new(locate(x, y, 1))
	D.name = "probe"
	D.glide_size = 4
	world.log << "FLY probe"
	for(var/t in 1 to 8)
		step(D, EAST)
		sleep(1)
	D.loc = null
