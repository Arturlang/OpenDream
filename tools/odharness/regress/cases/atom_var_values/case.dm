// Which values gender, luminosity, infra_luminosity, suffix and text accept

/proc/s(v)
	return isnull(v) ? "null" : istext(v) ? "'[v]'" : "[v]"
/proc/try_set(datum/D, name, v)
	try
		D.vars[name] = v
	catch(var/exception/e)
		return "threw [e.name], [s(D.vars[name])]"
	return s(D.vars[name])
/proc/regress_run()
	var/list/odd = list(
		"luminosity"=list(2.7, -2.7, 99, 1000000, -1000000, 1e30, "x", "3", null, list(1)),
		"infra_luminosity"=list(2.7, 1000000, -1000000, 1e30, "x", null),
		"gender"=list("male", "female", "plural", "neuter", "foo", "Male", "", null, 5, list("male")),
		"suffix"=list("t", "", 5, null, list(1), /obj),
		"text"=list("long", "", 5, null, list(1), /obj))
	for(var/T in list(/obj, /mob, /area, /image, /mutable_appearance, "turf"))
		for(var/n in odd)
			for(var/v in odd[n])
				var/D = T == "turf" ? locate(1,1,1) : new T
				if(n == "gender")
					D:gender = "female"
				if(n == "suffix")
					D:suffix = "was"
				regress_log("[T] [n] [istype(v, /list) ? "list" : s(v)]", try_set(D, n, v))
	var/obj/O = new
	O.luminosity += 1.5
	regress_log("+=", O.luminosity)
	O.luminosity += 0.6
	regress_log("+= again", O.luminosity)
	O.gender = "plural"
	try
		O.gender = 3
	catch(var/exception/e)
		regress_log("direct", "[e.name], [O.gender]")
	regress_log("the", "\the [O] \his \he")
