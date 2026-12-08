// The command bar: the default INPUT, where verbs are typed. drive.py writes go.txt with a step number; the scene
// empties the bar, gives it the keyboard and notes "N ready"; the driver types the step's keys. The scene notes
// each change of the bar's text ("N text=") and each verb that runs ("N call="), in events_<engine>.txt.
// Verbs cover: a unique prefix (sample), two with one prefix (test one, test two), a name set with mixed case,
// an underscore in the proc name, a verb and a longer one (look, lookup), a mob argument in view (poke: bob and
// bill stand next to the player), a text argument (echo).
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
	icon = 'arrow.dmi'
	icon_state = "floor"

/mob
	icon = 'arrow.dmi'
	icon_state = "arrow"

/mob/npc

var/global/step = 0

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	fdel("events_[ENGINE].txt")
	// A go.txt of a stopped run would start a step nobody asked for
	fdel("go.txt")
	var/mob/npc/B = new(locate(5, 4, 1))
	B.name = "bob"
	B = new(locate(3, 4, 1))
	B.name = "bill"
	note("login")
	spawn(5)
		watch_steps()
	spawn(5)
		watch_text()

/mob/proc/watch_steps()
	while(client)
		if(fexists("go.txt"))
			var/n = text2num(file2text("go.txt"))
			fdel("go.txt")
			winset(src, "input", "text=\"\";focus=true")
			sleep(2)
			step = n
			note("[n] ready")
		sleep(1)

/mob/proc/watch_text()
	var/last = ""
	while(client)
		var/t = winget(src, "input", "text")
		if(t != last)
			note("[step] text=[json_encode(t)]")
			last = t
		sleep(1)

/mob/verb/sample()
	note("[step] call=sample")

/mob/verb/test_one()
	note("[step] call=test one")

/mob/verb/test_two()
	note("[step] call=test two")

/mob/verb/mixed()
	set name = "Mixed Case Name"
	note("[step] call=Mixed Case Name")

/mob/verb/under_score()
	note("[step] call=under score")

/mob/verb/look()
	note("[step] call=look")

/mob/verb/lookup()
	note("[step] call=lookup")

/mob/verb/poke(mob/M in view())
	note("[step] call=poke [json_encode(M ? M.name : null)]")

/mob/verb/echo(t as text)
	note("[step] call=echo [json_encode(t)]")

// Draw at 60, not at world.fps (10): the OD probe takes one command a frame and each step sends several. The case
// was made when OD clients drew at the display's rate; key and menu handling do not depend on the frame rate.
/client
	fps = 60
