// An object with a true gc_destroyed still needs its Del() called when it loses its last ref

/datum/var/gc_destroyed

/datum/plain/Del()
	regress_log("Del", "datum, gc_destroyed [gc_destroyed]")
	..()

/datum/stay/Del()
	regress_log("Del", "datum that stays, gc_destroyed [gc_destroyed]")

/obj/thing/Del()
	regress_log("Del", "[name], gc_destroyed [gc_destroyed], loc [isnull(loc) ? "null" : loc]")
	..()

/image/thing/Del()
	regress_log("Del", "image, gc_destroyed [gc_destroyed]")
	..()

/area/thing/Del()
	regress_log("Del", "area")
	..()

/proc/make(type, gc)
	var/datum/D = new type
	D.gc_destroyed = gc
	return "\ref[D]"

/proc/on_map(turf/T, gc)
	var/obj/thing/O = new(T)
	O.gc_destroyed = gc

/proc/holder()
	var/obj/thing/H = new
	H.name = "holder"
	H.gc_destroyed = 1
	var/obj/thing/I = new(H)
	I.name = "inner"
	I.gc_destroyed = 1
	return I

/proc/regress_run()
	var/turf/T = locate(1, 1, 1)
	for(var/gc in list(null, 1, -2, 12345))
		for(var/type in list(/datum/plain, /datum/stay, /obj/thing, /image/thing, /area/thing))
			var/r = make(type, gc)
			regress_log("[type]", locate(r) ? "here" : "gone")
		on_map(T, gc)
		regress_log("on the map", T.contents.len)
		for(var/obj/O in T)
			O.loc = null
		regress_log("off the map", T.contents.len)
	var/obj/I = holder()
	regress_log("holder", "still held by inner")
	I.loc = null
	regress_log("inner", "out")
	I = null
	T.gc_destroyed = 1
	T = null
	T = locate(1, 1, 1)
	regress_log("turf", T.gc_destroyed)
