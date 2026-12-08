// TGMC's Spawn verb (pick_closest_path): input() as null|text, then input() as null|anything in list.
// Step N opens a popup titled "PN" and writes "N result=..." to events_od.txt when it returns.
//  1: list with null, its X: Cancel (null), as a Windows dialog
//  2: list with null, a double click on "c": c, as OK (BYOND)
//  3: text with null, its X: null
//  4: list with no null: its X does nothing (no Cancel); the case then presses OK (the default, b)
// Not recorded on BYOND: its popups take the user's focus.

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1

/turf
	icon = 'tiles.dmi'

/proc/note(text)
	text2file("[text]", "events_od.txt")

/proc/show(v)
	return isnull(v) ? "null" : "[v]"

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	fdel("events_od.txt")
	spawn(5)
		var/v = input(src, "Select a type", "P1", "b") as null|anything in list("a", "b", "c")
		note("1 result=[show(v)]")
		v = input(src, "Select a type", "P2", "b") as null|anything in list("a", "b", "c")
		note("2 result=[show(v)]")
		v = input(src, "Enter type to find", "P3") as null|text
		note("3 result=[show(v)]")
		v = input(src, "Select a type", "P4", "b") as anything in list("a", "b", "c")
		note("4 result=[show(v)]")

// 5: the verb's own prompt for its argument (TGMC: Spawn(object as text)), run with no argument. BYOND's has
// Cancel; its X stops the verb (no "5 result"). The case then runs it again and answers "foo".
/mob/verb/Spawn(object as text)
	note("5 result=[show(object)]")
