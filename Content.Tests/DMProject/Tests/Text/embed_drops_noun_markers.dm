// TG-20: /tg/'s traitor panel showed "１Traitor" for name = "\improper Traitor".
// BYOND 516 (byondtest): "[t]" and jointext() drop \proper and \improper of text; + keeps them.

/datum/embed_proto
	var/name = "\improper Traitor"

/proc/RunTest()
	var/datum/embed_proto/P = new
	var/p = "\proper Bob"
	ASSERT("[P.name]" == "Traitor")
	ASSERT("<a>[P.name]</a>" == "<a>Traitor</a>")
	ASSERT("[p]" == "Bob")
	ASSERT(jointext(list(P.name, p), " ") == "Traitor Bob")
	ASSERT(P.name + "" != "Traitor")
	ASSERT("\the [p]" == "Bob")
