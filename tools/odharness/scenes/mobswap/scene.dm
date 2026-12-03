// A change of body, as an admin does in TGMC (ctrl-click to spawn in as a mob): the new body has 16 overlays, each
// from an icon file the client has not loaded (o01.dmi .. o16.dmi, about 400 KB each, made by mkicons.py). BYOND
// shows the body whole. OD drew the overlays one by one as their files came, over a second (seen by the user).
// The client case writes go.txt; the scene then makes the body 2 tiles east and moves the client into it.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/mob
	icon = 'arrow.dmi'
	icon_state = "dot"

/mob/body
	name = "body"
	icon_state = "arrow"

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/mob/body/New()
	..()
	var/list/files = list('o01.dmi', 'o02.dmi', 'o03.dmi', 'o04.dmi', 'o05.dmi', 'o06.dmi', 'o07.dmi', 'o08.dmi',
		'o09.dmi', 'o10.dmi', 'o11.dmi', 'o12.dmi', 'o13.dmi', 'o14.dmi', 'o15.dmi', 'o16.dmi')
	var/n = 0
	for(var/file in files)
		n++
		overlays += image(file, "s[n < 10 ? "0" : ""][n]")

/mob/Login()
	..()
	if(istype(src, /mob/body))
		return
	loc = locate(3, 4, 1)
	fdel("events_[ENGINE].txt")
	note("login")
	spawn(5)
		while(client)
			if(fexists("go.txt"))
				fdel("go.txt")
				var/mob/body/B = new(locate(5, 4, 1))
				B.key = key
				note("swap")
				return
			sleep(1)
