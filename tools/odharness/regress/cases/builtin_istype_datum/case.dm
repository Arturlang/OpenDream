// TGMC REF() reads thing.datum_flags when istype(thing, /datum). OD said a filter is a /datum, and the read
// failed: "filter argument datum_flags not found" (code/__HELPERS/unsorted.dm,74). This records which built-in
// objects are a /datum.
/proc/check(name, thing)
	regress_log(name, "datum=[istype(thing, /datum)]")

/proc/regress_run()
	check("filter", filter(type = "blur", size = 1))
	var/obj/O = new
	O.filters += filter(type = "blur", size = 1)
	check("filters list", O.filters)
	check("filters entry", O.filters[1])
	check("image", image('icon.dmi'))
	check("mutable_appearance", new /mutable_appearance)
	check("icon", icon('icon.dmi'))
	check("matrix", matrix())
	check("list", list())
	check("generator", generator("num", 0, 1))
	check("particles", new /particles)
	check("savefile", new /savefile)
	check("sound", sound('icon.dmi'))
	check("regex", regex("a"))
	check("database", new /database)
	check("exception", EXCEPTION("x"))
	check("callee", callee)
	check("vector", vector(1, 2))
	check("obj", O)
	check("client", null)
	check("world", world)
