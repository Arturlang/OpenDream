// TG-10: /tg/ grav gen "gravity" filter stays. tg's add_filter/remove_filter set filters = a list of filter objects;
// gravity_animate() animates the filter with loop = -1. Removed while the loop runs, BYOND drops it.
// "grav": red outline "gravity" alone, removed at 3 s. "keep": green outline "keep" and the red one; at 3 s the red
// is removed, at 4 s "keep" is made blue (tg update_filters: filters = null, then the new list).
// Client case "filterremove".
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/mob
	icon = 'arrow.dmi'
	icon_state = "dot"

/obj/arrow
	icon = 'arrow.dmi'
	icon_state = "arrow"
	var/list/filter_cache = list()

/obj/arrow/proc/add_f(name, list/params)
	params["name"] = name
	filter_cache += filter(arglist(params))
	filters = filter_cache

/obj/arrow/proc/remove_f(name)
	var/list/kept = list()
	for(var/F in filter_cache)
		if(F:name != name)
			kept += F
	filter_cache = kept
	filters = filter_cache

/obj/arrow/proc/grav_animate()
	add_f("gravity", list("type" = "outline", "color" = "#FF0000", "size" = 1))
	var/F = filters["gravity"]
	animate(F, size = 3, time = 10, loop = -1)
	animate(size = 1, time = 10)

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/obj/arrow/G = new(locate(3, 6, 1))
	G.name = "grav"
	G.grav_animate()

	var/obj/arrow/K = new(locate(7, 6, 1))
	K.name = "keep"
	K.add_f("keep", list("type" = "outline", "color" = "#00FF00", "size" = 1))
	K.grav_animate()

	spawn(30)
		removegrav(G, K)

/proc/removegrav(obj/arrow/G, obj/arrow/K)
	G.remove_f("gravity")
	K.remove_f("gravity")
	world.log << "removed"
	sleep(10)
	K.filters = null
	K.filter_cache = list()
	K.add_f("keep", list("type" = "outline", "color" = "#0000FF", "size" = 1))
	world.log << "blue"
