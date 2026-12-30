// The value of usr during new. TGMC adds the order icons of a new human with add_hud_to(usr) in Initialize
var/mob/caller_mob
var/list/seen = list()

/proc/who(atom/A)
	if(isnull(usr))
		return "null"
	if(usr == caller_mob)
		return "caller"
	return usr == A ? "itself" : "other [usr.type]"

/proc/deeper(atom/A)
	return who(A)

// Created by a mob's var, before the mob's New()
/obj/noted
	name = "mob var"

/obj/noted/plain
	name = "plain mob var"

/obj/noted/New()
	seen += "[name] [isnull(usr) ? "null" : usr == caller_mob ? "caller" : "[usr.type]"]"

/datum/thing/New()
	regress_log("datum New", who(src))

/obj/thing/New()
	regress_log("obj New", who(src))
	..()

/turf/thing/New()
	regress_log("turf New", who(src))
	..()

/mob/thing
	var/obj/made = new /obj/noted

/mob/thing/New(loc, how)
	regress_log("[how]: mob New", who(src))
	regress_log("[how]: a proc it calls", deeper(src))
	..()
	regress_log("[how]: after ..()", who(src))
	new /obj/thing(loc)
	regress_log("[how]: after new obj", who(src))
	spawn(0)
		regress_log("[how]: spawn in New", who(src))
	sleep(1)
	regress_log("[how]: after a sleep in New", who(src))

/mob/thing/verb/make()
	regress_log("verb usr", usr == src ? "itself" : "other")
	new /mob/thing(null, "from a verb")
	regress_log("verb usr after", usr == src ? "itself" : "other")

/mob/plain
	var/obj/made = new /obj/noted/plain

/mob/nested/New()
	regress_log("outer New", who(src))
	new /mob/inner(null, src)
	regress_log("outer New after the inner one", who(src))

/mob/inner/New(loc, mob/outer)
	regress_log("inner New", usr == src ? "itself" : usr == outer ? "outer" : "[usr]")

/mob/changer/New()
	usr = caller_mob
	regress_log("usr set in New", who(src))

/mob/called/New()
	regress_log("New called as a proc", who(src))

/mob/called/proc/again()
	regress_log("proc usr", who(src))

/mob/deleted/New()
	return

/mob/deleted/Del()
	regress_log("mob Del", who(src))
	..()

/proc/make_all(how)
	regress_log("[how]: caller before", who(null))
	new /datum/thing
	new /obj/thing(locate(1, 1, 1))
	new /turf/thing(locate(3, 3, 1))
	new /mob/thing(locate(1, 1, 1), how)
	regress_log("[how]: caller after", who(null))
	new /mob/plain
	new /mob/nested
	new /mob/changer
	regress_log("[how]: caller after usr was set in New", who(null))
	var/mob/called/M = new
	M.again()
	M.New()
	regress_log("[how]: caller after M.New()", who(null))
	var/mob/deleted/D = new
	del(D)
	regress_log("vars", jointext(seen, ", "))
	seen.Cut()

/proc/regress_run()
	caller_mob = new /mob
	regress_log("caller mob's own usr", who(null))
	usr = null
	make_all("no usr")
	sleep(3)
	usr = caller_mob
	make_all("usr set")
	sleep(3)
	usr = caller_mob
	var/path = /mob/thing
	new path(null, "by path")
	sleep(3)
