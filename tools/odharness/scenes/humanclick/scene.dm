// Each Click() is logged to events_<engine>.txt as "name params".
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/turf/floor
	name = "floor"

/atom/Click(location, control, params)
	text2file("[name] [params]", "events_[ENGINE].txt")

/mob/eye/Login()
	fdel("events_[ENGINE].txt")
	..()
	winset(src, "map", "zoom=1;zoom-mode=normal")
	text2file("ready", "events_[ENGINE].txt")

// BYOND only lists atoms with a usable verb
/mob/verb/examinate(atom/A as mob|obj|turf in view())
	set name = "Examine"
