// DEV-50: the admin pod launcher in missile mode with the "Adminbomb" explosion (explosionBus: maxcap), fired at the
// station (tground.py --extra podmissile_probe.dm). As centcom_podlauncher.dm launch(): a temp centcompod in the pod
// storage area, cloned with duplicate_object() for each launch, update_appearance(), then a pod_landingzone. The
// player is made a ghost first (the explosions would kill it). Lines "ODPOD go N DX DY" at each launch (the pod shows
// about 2 s later: POD_TRANSIT 20, POD_FALLING 4, deleted on landing), "ODPOD done" at the end.
/datum/odround_extra/podmissile/run(client/C)
	var/mob/M = C?.mob
	if(!M)
		return
	M.ghostize(FALSE)
	sleep(20)
	M = C.mob
	var/area/storage = locate(/area/centcom/central_command_areas/supplypod/pod_storage) in GLOB.areas
	var/obj/structure/closet/supplypod/centcompod/temp_pod = new(storage ? pick(get_area_turfs(storage)) : null)
	temp_pod.effectMissile = TRUE
	// A 3 s fall (the launcher's own delay setting) so the probe's sprite list sees each pod several times
	temp_pod.delays = list(POD_TRANSIT = 20, POD_FALLING = 30, POD_OPENING = 30, POD_LEAVING = 30)
	temp_pod.explosionSize = list(GLOB.MAX_EX_DEVESTATION_RANGE, GLOB.MAX_EX_HEAVY_RANGE, GLOB.MAX_EX_LIGHT_RANGE, GLOB.MAX_EX_FLAME_RANGE)
	var/list/offsets = list(list(5, 0), list(-5, 0), list(0, 5), list(0, -5), list(4, 4))
	var/i = 0
	for(var/list/o in offsets)
		i++
		var/turf/T = locate(M.x + o[1], M.y + o[2], M.z)
		if(!T)
			continue
		var/obj/structure/closet/supplypod/centcompod/toLaunch = duplicate_object(temp_pod, GLOB.areas_by_type[/area/centcom/central_command_areas/supplypod/supplypod_temp_holding])
		toLaunch.update_appearance()
		new /obj/effect/pod_landingzone(T, toLaunch)
		world.log << "ODPOD go [i] [o[1]] [o[2]]"
		for(var/k in 1 to 12)
			sleep(5)
			if(QDELETED(toLaunch))
				world.log << "ODPOD state [i] t=[k * 5] deleted"
				break
			world.log << "ODPOD state [i] t=[k * 5] at=[toLaunch.x],[toLaunch.y],[toLaunch.z] px=[toLaunch.pixel_x] pz=[toLaunch.pixel_z] alpha=[toLaunch.alpha] plane=[toLaunch.plane] layer=[toLaunch.layer] inv=[toLaunch.invisibility] state=[toLaunch.icon_state] vis=[length(toLaunch.vis_contents)] flags=[toLaunch.appearance_flags] rt=[toLaunch.render_target]"
		sleep(40)
	world.log << "ODPOD done"
