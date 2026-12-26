// In BYOND a string with embedded values uses the value of the previous set statement
#define COST 4

/mob/verb/costly()
	set category = "Blob"
	set name = "Expand ([COST])"

/proc/RunTest()
	var/P = /mob/verb/costly
	ASSERT(P:name == "Blob")
