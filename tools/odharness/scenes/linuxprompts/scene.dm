// The extra windows a client can open, for the Linux client check (linux_prompt_test.py).
// Answers are logged to events_od.txt as "<verb>=<answer>".
/world
	view = 5
	maxx = 11
	maxy = 11
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tile.dmi'
	icon_state = "a"

/mob
	icon = 'tile.dmi'
	icon_state = "me"

// For the right-click menu
/obj/crate
	name = "crate"
	icon = 'tile.dmi'
	icon_state = "a"

/obj/crate/verb/open()
	set src in view()
	ev("open")

/proc/ev(t)
	text2file("[t]\n", "events_od.txt")

/world/New()
	..()
	fdel("events_od.txt")

/mob/Login()
	..()
	loc = locate(6, 6, 1)
	new /obj/crate(locate(7, 6, 1))
	ev("login")

// Same prompt as adminhelp
/mob/verb/asktext()
	var/t = input(src, "Please describe your problem concisely.", "Ask text") as text|null
	ev("asktext=[isnull(t) ? "null" : t]")

/mob/verb/askmessage()
	var/t = input(src, "Write some lines.", "Ask message") as message|null
	ev("askmessage=[isnull(t) ? "null" : t]")

/mob/verb/asknum()
	var/n = input(src, "How many?", "Ask number", 3) as num|null
	ev("asknum=[isnull(n) ? "null" : n]")

/mob/verb/asklist()
	var/t = input(src, "Pick one.", "Ask list") as null|anything in list("one", "two", "three")
	ev("asklist=[isnull(t) ? "null" : t]")

/mob/verb/askcolor()
	var/t = input(src, "Pick a color.", "Ask color") as color|null
	ev("askcolor=[isnull(t) ? "null" : t]")

/mob/verb/askalert()
	ev("askalert=[alert(src, "Are you sure?", "Ask alert", "Yes", "No")]")

// Two prompts at the same time
/mob/verb/asktwo()
	spawn(0)
		asktext()
	spawn(0)
		asknum()

/mob/verb/page()
	src << browse("<html><head><title>Page</title></head><body style='background:#00c080'>Page</body></html>", "window=page;size=300x200")

/mob/verb/pageclose()
	src << browse(null, "window=page")

/mob/verb/child(shown as num)
	winshow(src, "child", shown)

/mob/verb/bare(shown as num)
	winshow(src, "bare", shown)
