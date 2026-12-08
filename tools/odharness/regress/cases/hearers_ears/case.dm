// /tg/ speech: get_hearers_in_view() puts one /mob/oranges_ear on the turf of each hearer (loc set
// directly, no Move), calls hearers(range, turf) and keeps the ears found, then sets loc = null.
// Speech is heard only by what the ears give.
/turf/wall
	opacity = 1
	density = 1

/mob/ear
	var/tag_name

/mob/person

/proc/count_ears(list/L)
	. = 0
	for(var/mob/ear/E in L)
		.++

/proc/regress_run()
	for(var/x in 1 to 10)
		new /turf/wall(locate(x, 8, 1))
	var/turf/centre = locate(5, 5, 1)
	var/mob/person/speaker = new(centre)
	var/list/ears = list()
	for(var/i in 1 to 4)
		ears += new /mob/ear

	// Each round of speech: ears placed, hearers() read, ears taken away; all in one tick
	var/list/places = list(locate(5, 5, 1), locate(7, 5, 1), locate(2, 3, 1), locate(5, 9, 1))
	for(var/round in 1 to 3)
		for(var/i in 1 to 4)
			var/mob/ear/E = ears[i]
			E.loc = places[i]
		regress_log("round [round] hearers ears", count_ears(hearers(6, centre)))
		regress_log("round [round] viewers ears", count_ears(viewers(6, centre)))
		regress_log("round [round] view ears", count_ears(view(6, centre)))
		regress_log("round [round] hearers of mob", count_ears(hearers(6, speaker)))
		regress_log("round [round] ohearers ears", count_ears(ohearers(6, centre)))
		for(var/mob/ear/E in ears)
			E.loc = null
		regress_log("round [round] after unassign", count_ears(hearers(6, centre)))

	// Ears placed one tick, read the next
	for(var/i in 1 to 4)
		var/mob/ear/E = ears[i]
		E.loc = places[i]
	sleep(1)
	regress_log("next tick hearers ears", count_ears(hearers(6, centre)))

	// The speaker moves by loc, then speaks
	speaker.loc = locate(2, 2, 1)
	regress_log("moved speaker hearers ears", count_ears(hearers(6, speaker)))
	for(var/mob/ear/E in ears)
		E.loc = null
	var/mob/ear/near = ears[1]
	near.loc = locate(3, 2, 1)
	regress_log("near ear after move", count_ears(hearers(6, speaker)))
