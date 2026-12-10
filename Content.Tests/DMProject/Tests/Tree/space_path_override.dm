// NSV13 keybinding/overmap.dm: "full name = x" in a type body.
// BYOND 516: it makes the subtype /full with name = x; the next line is on the outer type again.
/datum/kb
	var/name = "a"
	var/description = "d"

/datum/kb/sub
	name = "sub"
	full name = "Full"
	description = "after"

/proc/RunTest()
	var/datum/kb/sub/k = new
	ASSERT(k.name == "sub")
	ASSERT(k.description == "after")
	var/full_type = text2path("/datum/kb/sub/full")
	ASSERT(full_type)
	var/datum/kb/f = new full_type
	ASSERT(f.name == "Full")
	ASSERT(f.description == "after")
	ASSERT(istype(f, /datum/kb/sub))
