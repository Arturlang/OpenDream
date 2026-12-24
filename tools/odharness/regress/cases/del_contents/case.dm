// del() of a movable left the things in it alive at no loc. BYOND deletes them too, at any depth.

/var/obj/thing/the_box

/proc/loc_name(atom/A)
	if(isnull(A.loc))
		return "null"
	return "[A.loc.type]"

/obj/thing
	var/mode
	var/other

/obj/thing/New(loc, n, m)
	name = n
	mode = m
	..()

/obj/thing/Del()
	if(mode == "quiet")
		return ..()
	var/list/names = list()
	for(var/atom/movable/A in src)
		names += A.name
	regress_log("Del [name]", "[x],[y],[z] loc=[loc_name(src)] holds=[jointext(names, ",")]")
	switch(mode)
		if("dump")
			for(var/atom/movable/A in src)
				A.loc = loc
		if("save other")
			var/atom/movable/A = other
			regress_log("other", isnull(A) ? "null" : "[A.name] loc=[loc_name(A)]")
			regress_log("the box", isnull(the_box) ? "null" : "loc=[loc_name(the_box)] holds [the_box.contents.len], other's loc is it [A.loc == the_box]")
			if(A)
				A.loc = locate(1, 1, 1)
		if("kill other")
			del(other)
		if("fill")
			new /obj/thing(src, "late")
		if("back")
			loc = locate(2, 2, 1)
	..()

/obj/thing/Move()
	regress_log("Move", name)
	return ..()

/obj/thing/Exited(atom/movable/A)
	regress_log("Exited [name]", A.name)
	..()

/obj/thing/Uncrossed(atom/movable/A)
	regress_log("Uncrossed [name]", A.name)
	..()

/turf/Exited(atom/movable/A)
	regress_log("turf Exited", A.name)
	..()

/turf/other

/mob/guy/New(loc, n)
	name = n
	..()

/mob/guy/Del()
	if(!loc && !contents.len)
		return ..()
	regress_log("Del mob [name]", "[x],[y],[z] loc=[loc_name(src)] holds=[contents.len]")
	..()

/proc/say_all(title, list/things)
	var/list/out = list()
	for(var/atom/movable/A in world)
		out += "[A.name]@[loc_name(A)]"
	// world.contents has its own order in each engine
	for(var/i in 1 to out.len)
		for(var/j in i + 1 to out.len)
			if(sorttext(out[i], out[j]) < 0)
				out.Swap(i, j)
	regress_log("[title] left", jointext(out, " "))
	var/alive = 0
	for(var/A in things)
		if(!isnull(A))
			alive++
	regress_log("[title] refs", "[alive] of [things.len]")
	for(var/obj/thing/A in world)
		A.mode = "quiet"
	for(var/atom/movable/A in world)
		del(A)

/proc/nested(m, m2)
	var/turf/T = locate(5, 5, 1)
	var/obj/thing/box = new(T, "box", m)
	var/obj/thing/a = new(box, "a", m2)
	var/obj/thing/bag = new(box, "bag")
	var/obj/thing/b = new(bag, "b")
	var/obj/thing/c = new(bag, "c")
	var/obj/thing/d = new(c, "d")
	var/obj/thing/e = new(box, "e")
	var/mob/guy/M = new(box, "guy")
	var/obj/thing/held = new(M, "held")
	the_box = box
	a.other = e
	return list(box, a, bag, b, c, d, e, M, held)

/proc/unheld()
	var/obj/thing/box = new(null, "loose box")
	new /obj/thing(box, "in loose box")
	box = null

/proc/late(mob/M)
	set waitfor = 0
	sleep(1)
	regress_log("late", isnull(M) ? "null" : "mob")

/proc/regress_run()
	for(var/list/modes in list(list(null, null), list("dump", null), list("fill", null), list(null, "save other"), list(null, "kill other"), list(null, "back")))
		var/title = "[modes[1]]/[modes[2]]"
		regress_log("== [title]", null)
		var/list/things = nested(modes[1], modes[2])
		late(things[8])
		del(things[1])
		say_all(title, things)
		sleep(2)

	regress_log("== a mob with things", null)
	var/list/things = nested()
	del(things[8])
	say_all("mob", things)

	regress_log("== turf replaced", null)
	things = nested()
	var/turf/T = locate(5, 5, 1)
	new /turf/other(T)
	T = locate(5, 5, 1)
	regress_log("turf", "[T.type] [T.contents.len]")
	say_all("turf", things)

	regress_log("== no loc, no ref", null)
	unheld()
	sleep(1)
	say_all("loose", list())
