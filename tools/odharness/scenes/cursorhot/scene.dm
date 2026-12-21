// RW's pointers are 64x64 with the tip drawn at the middle and no hotspot line. Verbs set
// client.mouse_pointer_icon: plain (64x64, none), hot (64x64, hotspot = 10,50), small (32x32, none).
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = "7x7"
	maxx = 10
	maxy = 10
	maxz = 1
	mob = /mob/player

/mob/player/Login()
	..()
	loc = locate(5, 5, 1)
	fdel("events_[ENGINE].txt")
#ifdef START_HOT
	hot()
#elif defined(START_SMALL)
	small()
#else
	plain()
#endif

/mob/player/verb/plain()
	client.mouse_pointer_icon = 'plain.dmi'
	text2file("pointer plain", "events_[ENGINE].txt")

/mob/player/verb/hot()
	client.mouse_pointer_icon = 'hot.dmi'
	text2file("pointer hot", "events_[ENGINE].txt")

/mob/player/verb/small()
	client.mouse_pointer_icon = 'small.dmi'
	text2file("pointer small", "events_[ENGINE].txt")
