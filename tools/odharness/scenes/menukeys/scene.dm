// Keys in the right-click menu. The tile east of the player holds pear, plum and banana (drawn in that order,
// top first) on a floor, so the menu reads: pear, plum, banana, floor. Each takes the verbs Alpha, Another,
// Beta and Gamma. drive.py writes go.txt with a step number before it opens the menu; a verb that runs notes
// "N call=<verb> <target>" in events_<engine>.txt.
// The Any macro notes "N key=<key>" for each key the game gets, the T macro "N key=Tmacro".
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

/turf/floor
	name = "floor"
	icon = 'arrow.dmi'
	icon_state = "floor"

/obj/thing
	icon = 'arrow.dmi'
	icon_state = "dot"

/mob
	icon = 'arrow.dmi'
	icon_state = "arrow"

var/global/step = 0

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	fdel("events_[ENGINE].txt")
	// A go.txt of a stopped run would start a step nobody asked for
	fdel("go.txt")
	var/obj/thing/T = new(locate(5, 4, 1))
	T.name = "pear"
	T.layer = 5
	T = new(locate(5, 4, 1))
	T.name = "plum"
	T.layer = 4
	T = new(locate(5, 4, 1))
	T.name = "banana"
	T.layer = 3
	verbs += /mob/proc/verb_alpha // not "alpha": BYOND has a built-in of that name
	verbs += /mob/proc/another
	verbs += /mob/proc/beta
	verbs += /mob/proc/gamma
	note("login")
	spawn(5)
		while(client)
			if(fexists("go.txt"))
				var/n = text2num(file2text("go.txt"))
				fdel("go.txt")
				step = n
				note("[n] ready")
			sleep(1)

/mob/proc/verb_alpha(atom/A as obj|mob|turf in view())
	set name = "Alpha"
	note("[step] call=Alpha [A.name]")

/mob/proc/another(atom/A as obj|mob|turf in view())
	set name = "Another"
	note("[step] call=Another [A.name]")

/mob/proc/beta(atom/A as obj|mob|turf in view())
	set name = "Beta"
	note("[step] call=Beta [A.name]")

/mob/proc/gamma(atom/A as obj|mob|turf in view())
	set name = "Gamma"
	note("[step] call=Gamma [A.name]")

/client/verb/KeyDown(_key as text)
	set instant = TRUE
	set hidden = TRUE
	note("[step] key=[_key]")

// Draw at 60, not at world.fps (10): the OD probe takes one command a frame and each step sends several. The case
// was made when OD clients drew at the display's rate; key and menu handling do not depend on the frame rate.
/client
	fps = 60
