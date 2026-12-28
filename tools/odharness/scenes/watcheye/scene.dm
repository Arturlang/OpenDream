// Sets client.eye to another player's mob, like TGMC's hive status watch button
/world
	view = 4
	maxx = 100
	maxy = 100
	maxz = 2
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'ghost.dmi'
	icon_state = "ghost"

var/players = 0
var/mob/npc

/world/New()
	..()
	npc = new(locate(50, 50, 2))
	npc.name = "npc"

/mob/player
	var/placed = FALSE

/mob/player/Login()
	..()
	if(placed)
		return
	placed = TRUE
	name = "player[++players]"
	loc = locate(players * 30, 20, 1)

/mob/verb/watch(called as text)
	client.perspective = EYE_PERSPECTIVE
	for(var/mob/M in world)
		if(M.name == called)
			client.eye = M

/mob/verb/stopwatch()
	client.eye = client.mob
	client.perspective = MOB_PERSPECTIVE

/mob/verb/walkoff()
	for(var/i in 1 to 6)
		step(src, EAST)
		sleep(2)

/mob/verb/become()
	npc.key = key
