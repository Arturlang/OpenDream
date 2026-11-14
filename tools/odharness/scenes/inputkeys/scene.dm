// Keyboard use of input() and alert(). Step N opens a popup titled "PN"; the driver presses keys in it and reads
// "N result=..." from events_<engine>.txt. A step whose popup stays open is closed by the driver with Enter.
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

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/show(v)
	if(isnull(v))
		return "null"
	if(istext(v))
		return "\"[replacetext(v, "\n", "\\n")]\""
	return "[v]"

/mob/Login()
	..()
	fdel("events_[ENGINE].txt")
	spawn(10)
		run_steps()

/mob/proc/run_steps()
	var/list/fruit = list("apple", "banana", "cherry", "blueberry")
	// The driver writes the steps to run (one line, numbers split by spaces; empty for all)
	note("ready")
	while(!fexists("steps.txt"))
		sleep(1)
	var/list/only = splittext(replacetext(file2text("steps.txt"), "\n", ""), " ")
	fdel("steps.txt")
	for(var/n in 1 to 19)
		if(length(only) && only[1] != "" && !("[n]" in only))
			continue
		note("[n] open")
		var/r
		switch(n)
			if(1, 2, 3)
				r = input(src, "text, cancel allowed", "P[n]", "abc") as null|text
			if(4)
				r = input(src, "text, no cancel", "P[n]", "abc") as text
			if(5)
				r = input(src, "num", "P[n]", 5) as null|num
			if(6, 7, 8, 9, 10)
				r = input(src, "list, cancel allowed", "P[n]", "banana") as null|anything in fruit
			if(11)
				r = input(src, "list, no cancel", "P[n]", "banana") as anything in fruit
			if(12, 13, 14)
				r = alert(src, "alert", "P[n]", "One", "Two", "Three")
			if(15, 16, 17)
				r = input(src, "message", "P[n]", "abc") as null|message
			if(18, 19)
				var/list/long = list()
				for(var/i in 1 to 40)
					long += "item[i < 10 ? "0" : ""][i]"
				r = input(src, "long list", "P[n]", "item35") as null|anything in long
		note("[n] result=[show(r)]")
	note("all done")
