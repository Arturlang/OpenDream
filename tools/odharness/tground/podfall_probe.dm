// ICON-36: /tg/ supply pods landing near the player (tground.py --extra podfall_probe.dm). Six pods, one each 8 s, as
// the express console sends them (pod_landingzone with the plain supplypod and an item inside). Lines "ODPOD go N X Y"
// when a pod is launched (it shows about 3 s later, lands 0.4 s after that), "ODPOD done" at the end.
/datum/odround_extra/pods/run(client/C)
	var/mob/M = C?.mob
	if(!M)
		return
	var/list/spots = list()
	for(var/turf/open/floor/T in range(3, M))
		if(T == get_turf(M) || T.is_blocked_turf())
			continue
		spots += T
	for(var/i in 1 to 6)
		if(!length(spots))
			break
		var/turf/T = pick_n_take(spots)
		new /obj/effect/pod_landingzone(T, /obj/structure/closet/supplypod, new /obj/item/toy/plush/carpplushie)
		world.log << "ODPOD go [i] [T.x - M.x] [T.y - M.y]"
		sleep(80)
	world.log << "ODPOD done"
