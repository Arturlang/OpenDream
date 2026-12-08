// view() and oview() with a client: the client as center, usr as the default center, client.eye on another atom,
// and the mob's sight (PARITY-6). Log: events_<engine>.txt.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 3
	maxx = 15
	maxy = 15
	maxz = 1
	mob = /mob/vs

/turf
	icon = 'tiles.dmi'
	icon_state = "white"

/turf/w
	icon_state = "black"
	opacity = 1

/world/New()
	..()
	fdel("events_[ENGINE].txt")
	for(var/y in 1 to 15)
		new /turf/w(locate(7, y, 1))

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/obj/eyeobj
	name = "eyeobj"

// Center of a list: the turf with the most tiles round it. Here: which marked tiles are in it.
/proc/S(list/L)
	var/turfs = 0
	var/x8 = 0
	var/list/names = list()
	for(var/atom/A in L)
		if(isturf(A))
			turfs++
			if(A.x == 8)
				x8++
			if((A.x == 5 && A.y == 5) || (A.x == 11 && A.y == 11))
				names += "T[A.x]:[A.y]"
		else if(!isarea(A))
			names += A.name
	return "len=[length(L)] turfs=[turfs] x8=[x8] [jointext(names, ",")]"

/mob/vs
	name = "vsmob"
	icon = 'tiles.dmi'
	icon_state = "white"

/mob/vs/Login()
	..()
	loc = locate(5, 5, 1)
	spawn(5)
		Measure()

/mob/vs/proc/Forms(tag)
	var/client/C = client
	note("[tag] view(3,C)=[S(view(3, C))]")
	note("[tag] oview(3,C)=[S(oview(3, C))]")
	note("[tag] view(C,3)=[S(view(C, 3))]")
	note("[tag] view(3)=[S(view(3))]")
	note("[tag] view()=[S(view())]")
	note("[tag] oview(3)=[S(oview(3))]")
	note("[tag] view(3,src)=[S(view(3, src))]")
	note("[tag] viewers(3,C)=[S(viewers(3, C))] hearers(3,C)=[S(hearers(3, C))]")
	note("[tag] range(3,C)=[S(range(3, C))]")

/mob/vs/proc/Measure()
	var/client/C = client
	var/obj/eyeobj/E = new(locate(11, 11, 1))
	for(var/s in list(0, BLIND, SEE_THRU))
		sight = s
		Forms("eye=mob s=[s]")
	for(var/p in list(MOB_PERSPECTIVE, EYE_PERSPECTIVE))
		C.perspective = p
		C.eye = E
		for(var/s in list(0, BLIND, SEE_THRU))
			sight = s
			Forms("eye=obj persp=[p] s=[s]")
		C.eye = src
	C.perspective = MOB_PERSPECTIVE
	sight = 0
	// An eye near the mob, on its side of the wall; an obj in the mob
	new /obj/held(src)
	E.loc = locate(6, 6, 1)
	for(var/p in list(MOB_PERSPECTIVE, EYE_PERSPECTIVE))
		C.perspective = p
		C.eye = E
		note("near persp=[p] view(3,C)=[S(view(3, C))] tiles=[T(view(3, C))]")
		note("near persp=[p] oview(3,C)=[S(oview(3, C))]")
		C.eye = src
	C.perspective = MOB_PERSPECTIVE
	note("near eye=mob view(3,C)=[S(view(3, C))] oview(3,C)=[S(oview(3, C))]")
	note("done")

/obj/held
	name = "held"

// The x and y bounds of the turfs in a list
/proc/T(list/L)
	var/x0 = 99
	var/x1 = 0
	var/y0 = 99
	var/y1 = 0
	for(var/turf/A in L)
		x0 = min(x0, A.x)
		x1 = max(x1, A.x)
		y0 = min(y0, A.y)
		y1 = max(y1, A.y)
	return "x [x0]-[x1] y [y0]-[y1]"
