// Shared part of each regression world. A case defines regress_run() and calls regress_log() for each
// value to check. regress.py compares the lines with the BYOND result in golden/<case>.txt.
#ifdef OPENDREAM
#define REGRESS_ENGINE "od"
#else
#define REGRESS_ENGINE "byond"
#endif

/world
	maxx = 10
	maxy = 10
	maxz = 1


var/regress_file = "regress_[REGRESS_ENGINE].txt"

/proc/regress_log(name, value)
	text2file("[name]\t[value]\n", regress_file)

/world/New()
	..()
	spawn(1)
		regress_run()
		text2file("#DONE\n", regress_file)


