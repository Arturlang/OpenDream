// call("/proc/name")() accepts the same paths as text2path(). That's only full paths, and not BYOND's own procs.
/proc/called(a, b)
	return "called([isnull(a) ? "null" : a], [isnull(b) ? "null" : b])"

/verb/called_verb()
	return "called_verb"

/world/proc/world_called(a)
	return "world_called [a] [src == world]"

/datum/thing/proc/on_thing(a)
	return "on_thing [a] src=[isnull(src) ? "null" : src.type]"

/datum/thing/child/on_thing(a)
	return "child [a]"

/datum/thing/verb/thing_verb()
	return "thing_verb"

/datum/thing/proc/try_call(p)
	return call(p)(-1)

/proc/try_call(p)
	try
		return call(p)(-1)
	catch(var/exception/e)
		return "ERR [e.name]"

/proc/wrap(name, list/arguments)
	return call("/proc/[name]")(arglist(arguments))

/proc/regress_run()
	var/datum/thing/child/T = new
	for(var/path in list("/proc/called", "called", "proc/called", "/called", "/proc/called/", " /proc/called", "/PROC/called", "/proc/Called",
			"//proc/called", "/proc//called", "/proc/abs", "abs", "/proc/json_encode", "/proc/text2num", "/proc/jointext", "/proc/no_such", "/proc/", "/proc", "",
			"/verb/called_verb", "/proc/called_verb", "/verb/called", "/world/proc/world_called", "/world/world_called", "/proc/world_called",
			"/datum/thing/proc/on_thing", "/datum/thing/on_thing", "/datum/thing/child/proc/on_thing", "/datum/thing/verb/thing_verb",
			"/datum/thing/proc/thing_verb"))
		var/found = text2path(path)
		regress_log("text2path '[path]'", isnull(found) ? "null" : "[found]")
		regress_log("call '[path]'", try_call(path))

	regress_log("call(/proc/called)", try_call(/proc/called))
	regress_log("call(/verb/called_verb)", try_call(/verb/called_verb))
	regress_log("call(/datum/thing/proc/on_thing)", try_call(/datum/thing/proc/on_thing))
	regress_log("path value in a datum", T.try_call(/datum/thing/proc/on_thing))
	regress_log("text path in a datum", T.try_call("/datum/thing/proc/on_thing"))
	regress_log("path value on a datum", call(T, /datum/thing/proc/on_thing)(1))
	regress_log("arglist", wrap("called", list(1, 2)))
	regress_log("arglist by name", wrap("called", list("b" = 1, "a" = 2)))
	regress_log("named argument", call("/proc/called")(b = 3))
	for(var/name in list("/proc/called", "called", "on_thing", "thing_verb", "/datum/thing/proc/on_thing"))
		regress_log("hascall '[name]'", hascall(T, name))
