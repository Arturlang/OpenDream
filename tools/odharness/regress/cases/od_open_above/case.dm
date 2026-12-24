// OpenDream only (golden by hand): an open turf shows the turf under it by its vis_contents. When a ship takes off, its
// turf objects go to its level and other ones take their places: the open turf then shows what is there now, and the
// ship again when it lands. Another holder of a ship turf (a screen, a turf somewhere else) keeps the ship's turf.

/world
	maxx = 20
	maxy = 20
	maxz = 2
	turf = /turf/ground
	fps = 20

/turf/ground
/turf/hull
/turf/open

/proc/shown(turf/T)
	. = list()
	for(var/turf/V in T.vis_contents)
		. += "[V.type] [V.x],[V.y] ship [V.z > 2]"
	return "[length(.)]: [jointext(., "; ")]"

/proc/regress_run()
	for(var/turf/T in block(locate(3, 3, 1), locate(5, 5, 1)))
		new /turf/hull(T)
	for(var/turf/T in block(locate(2, 2, 2), locate(6, 6, 2)))
		var/turf/A = new /turf/open(T)
		A.vis_contents += locate(A.x, A.y, 1)
	var/turf/middle = locate(4, 4, 2)
	var/turf/beside = locate(2, 4, 2)
	var/turf/elsewhere = locate(12, 12, 2)
	elsewhere.vis_contents += locate(4, 4, 1)
	var/obj/screen = new
	screen.vis_contents += locate(4, 4, 1)
	var/datum/od_grid/ship = new(locate(3, 3, 1), locate(5, 5, 1))
	regress_log("before", shown(middle))
	ship.undock()
	regress_log("in the air", shown(middle))
	regress_log("beside", shown(beside))
	regress_log("elsewhere", shown(elsewhere))
	var/turf/on_screen = screen.vis_contents[1]
	regress_log("screen", "[on_screen.type] ship [on_screen.z > 2]")
	ship.release()
	regress_log("landed", shown(middle))
	regress_log("landed beside", shown(beside))
