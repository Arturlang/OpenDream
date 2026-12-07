// Keyboard use of input() and alert(). Step N opens a popup titled "PN"; the driver presses keys in it and reads
// "N result=..." from events_<engine>.txt. A step whose popup stays open is closed by the driver with Enter.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

#define LAST_STEP 63

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/show(v)
	if(isnull(v))
		return "null"
	if(istext(v))
		return "\"[replacetext(replacetext(v, "\n", "\\n"), "\t", "\\t")]\""
	return "[v]"

/mob/Login()
	..()
	loc = locate(4, 2, 1)
	fdel("events_[ENGINE].txt")
	spawn(10)
		run_steps()

/mob/var/first_done

// Steps 59-61: after the popup closes, do the arrow keys move the mob (the map has the keyboard again)?
/mob/proc/note_moved(n, turf/old)
	for(var/i in 1 to 30)
		if(loc != old)
			break
		sleep(1)
	note("[n] moved=[loc != old ? 1 : 0]")

/mob/proc/first_prompt(n)
	var/a = input(src, "first of two", "P[n]a", "first") as null|text
	note("[n] first=[show(a)]")
	first_done = 1

/mob/proc/run_steps()
	var/list/fruit = list("apple", "banana", "cherry", "blueberry")
	var/list/long = list()
	for(var/i in 1 to 40)
		long += "item[i < 10 ? "0" : ""][i]"
	// The driver writes the steps to run (one line, numbers split by spaces; empty for all)
	note("ready")
	while(!fexists("steps.txt"))
		sleep(1)
	var/list/only = splittext(replacetext(file2text("steps.txt"), "\n", ""), " ")
	fdel("steps.txt")
	for(var/n in 1 to LAST_STEP)
		if(length(only) && only[1] != "" && !("[n]" in only))
			continue
		var/turf/old = loc
		if(n == 62)
			first_done = 0
			spawn()
				first_prompt(n)
			sleep(5)
		note("[n] open")
		var/r
		switch(n)
			if(1, 2, 3, 20 to 26, 59)
				r = input(src, "text, cancel allowed", "P[n]", "abc") as null|text
			if(4, 27)
				r = input(src, "text, no cancel", "P[n]", "abc") as text
			if(5, 28 to 31, 63)
				r = input(src, "num", "P[n]", 5) as null|num
			if(6 to 10, 32 to 40, 60)
				r = input(src, "list, cancel allowed", "P[n]", "banana") as null|anything in fruit
			if(11, 41)
				r = input(src, "list, no cancel", "P[n]", "banana") as anything in fruit
			if(12, 13, 14, 45 to 53, 61)
				r = alert(src, "alert", "P[n]", "One", "Two", "Three")
			if(54)
				r = alert(src, "alert, one button", "P[n]", "Yes")
			if(15, 16, 17, 55 to 58)
				r = input(src, "message", "P[n]", "abc") as null|message
			if(18, 19, 42, 43, 44)
				r = input(src, "long list", "P[n]", "item35") as null|anything in long
			if(62)
				r = input(src, "second of two", "P[n]", "second") as null|text
		note("[n] result=[show(r)]")
		if(n >= 59 && n <= 61)
			note_moved(n, old)
		if(n == 62)
			while(!first_done)
				sleep(1)
	note("all done")

// Draw at 60, not at world.fps (10): the OD probe takes one command a frame and each step sends several. The case
// was made when OD clients drew at the display's rate; key and menu handling do not depend on the frame rate.
/client
	fps = 60
