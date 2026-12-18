// PERF-44 b: a /tg/ blast's state burst has thousands of new looks a frame (atoms hit, set on fire, thrown). Here 60
// atoms of 20 overlays each (a /tg/ human has 20-30) change a var that is not an overlay (alpha) each tick while the
// verb churn SECONDS runs. Logs "CHURN start" and "CHURN end".
/world
	view = 5
	maxx = 11
	maxy = 11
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
	loc = locate(6, 6, 1)
	if(!length(bodies))
		for(var/i in 1 to 60)
			var/obj/body/B = new(locate(1 + (i % 11), 1 + round(i / 11), 1))
			for(var/k in 1 to 20)
				var/mutable_appearance/MA = new()
				MA.icon = 'tiles.dmi'
				MA.icon_state = "o[k % 5]"
				MA.pixel_x = k
				B.overlays += MA
			bodies += B
	world.log << "CHURN ready"

var/list/bodies = list()

/obj/body
	icon = 'tiles.dmi'
	icon_state = "body"

/mob/verb/churn(seconds as num)
	set hidden = 1
	world.log << "CHURN start"
	var/end = world.time + seconds * 10
	var/a = 0
	while(world.time < end)
		a = !a
		for(var/obj/body/B as anything in bodies)
			B.alpha = a ? 254 : 255
		sleep(world.tick_lag)
	world.log << "CHURN end"
